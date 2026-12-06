using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anno1800Mcp.Core;

/// <summary>
/// Lädt Lua\mcp_lib.lua bei Bedarf ins Spiel (global g_McpLib) und ruft Funktionen daraus auf.
/// Die Version ist ein Hash des Dateiinhalts: geänderte Bibliothek → wird automatisch neu geladen.
/// </summary>
public sealed class LuaLibrary(BridgeClient bridge, ActivityLog log)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    private static string SourcePath => Path.Combine(AppContext.BaseDirectory, "Lua", "mcp_lib.lua");

    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        var src = await File.ReadAllTextAsync(SourcePath, ct);
        var version = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(src)))[..10].ToLowerInvariant();

        await _lock.WaitAsync(ct);
        try
        {
            var r = await bridge.EvalAsync("return g_McpLib and g_McpLib.version", TimeSpan.FromSeconds(5), ct);
            if (r.Ok && r.Result is { ValueKind: JsonValueKind.String } v && v.GetString() == version) return;

            var load = await bridge.EvalAsync(src.Replace("__VERSION__", version), TimeSpan.FromSeconds(10), ct);
            if (!load.Ok) throw new InvalidOperationException("Lua-Bibliothek konnte nicht geladen werden: " + load.Error);
            log.Add("Bridge", $"Lua-Bibliothek {version} geladen");
        }
        finally { _lock.Release(); }
    }

    /// <summary>Ruft einen Lua-Ausdruck mit g_McpLib auf (z. B. "g_McpLib.scanOwn()") und gibt das Ergebnis zurück.</summary>
    public async Task<JsonElement> CallAsync(string expression, TimeSpan timeout, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);
        var r = await bridge.EvalAsync("return " + expression, timeout, ct);
        if (!r.Ok) throw new InvalidOperationException("Lua-Fehler: " + r.Error);
        return r.Result ?? default;
    }

    /// <summary>
    /// Führt einen langen Lua-Ausdruck als Job in einem eigenen Lua-Thread aus (g_McpLib.start) und fragt das Ergebnis ab.
    /// Wirft das Spiel beim Lesen eine C++-Ausnahme, beendet die Engine nur den Job-Thread; das wird hier am fehlenden
    /// Lebenszeichen erkannt und mit dem zuletzt gelesenen Objekt gemeldet. Die Bridge selbst läuft weiter.
    /// </summary>
    public async Task<JsonElement> RunJobAsync(string expression, TimeSpan timeout, CancellationToken ct = default)
    {
        var start = await CallAsync($"g_McpLib.start(function() return {expression} end)", TimeSpan.FromSeconds(15), ct);
        if (start.TryGetProperty("error", out var busy))
            throw new InvalidOperationException($"Lua-Job läuft noch (Job {start.GetProperty("job")}): {busy.GetString()}");
        var id = start.GetProperty("job").GetInt32();
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            await Task.Delay(300, ct);
            var j = await CallAsync($"g_McpLib.job({id})", TimeSpan.FromSeconds(10), ct);
            var state = j.GetProperty("state").GetString();
            switch (state)
            {
                case "done":
                    return j.TryGetProperty("result", out var res) ? res.Clone() : default;
                case "error":
                    throw new InvalidOperationException("Lua-Fehler im Job: " + (j.TryGetProperty("error", out var e) ? e.GetString() : "?"));
                case "unknown":
                    throw new InvalidOperationException($"Lua-Job {id} unbekannt (Bibliothek neu geladen?).");
            }
            // "running": Lebenszeichen prüfen (Spielzeit os.time, läuft beim Pausieren nicht weiter)
            long now = j.GetProperty("now").GetInt64(), beat = j.TryGetProperty("beat", out var b) ? b.GetInt64() : now;
            if (now - beat > 8)
            {
                var lastOid = j.TryGetProperty("lastOid", out var lo) && lo.ValueKind == JsonValueKind.Number ? lo.GetUInt64() : 0;
                var lastGuid = j.TryGetProperty("lastGuid", out var lg) && lg.ValueKind == JsonValueKind.Number ? lg.GetInt32() : 0;
                var count = j.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0;
                await CallAsync($"g_McpLib.dropJob({id})", TimeSpan.FromSeconds(5), ct);
                var msg = $"Lua-Job abgebrochen (Ausnahme im Spiel) nach {count} Objekten, zuletzt Objekt {lastOid} " +
                          $"(Area {(lastOid >> 32) & 0xFFFF}, Objekt-ID {lastOid & 0xFFFFFFFF}, GUID {lastGuid}).";
                log.Add("Bridge", msg);
                throw new InvalidOperationException(msg);
            }
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Lua-Job {id} nach {timeout.TotalSeconds:0} s nicht fertig.");
        }
    }
}
