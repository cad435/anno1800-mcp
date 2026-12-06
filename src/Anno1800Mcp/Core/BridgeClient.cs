using System.Diagnostics;
using System.Text.Json;

namespace Anno1800Mcp.Core;

public sealed record BridgeHeartbeat(string? Version, long Time, double Clock, long Tick, int Starts, string? LastId, string? LastError, DateTime FileTime,
    string? Mode = null)
{
    public TimeSpan Age => DateTime.Now - FileTime;
    public bool Alive => Age < TimeSpan.FromSeconds(10);
}

public sealed record BridgeResponse(long Id, bool Ok, JsonElement? Result, string? Error, int Ms, double RoundTripMs);

/// <summary>
/// Spricht über Dateien mit dem Lua-Bridge-Mod im Spiel (siehe mod/[MCP] Lua Bridge/data/scripts_mcp/bridge.lua).
/// request.lua (erste Zeile "--id=n") → Bridge führt aus → response.json mit gleicher id.
/// </summary>
public sealed class BridgeClient(AnnoPaths paths)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    // Zeitbasierte Start-ID, damit eine neu gestartete App nicht die letzte ID der Bridge wiederverwendet.
    private long _nextId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 1_000_000_000_000;

    private string Dir => paths.BridgeDir;

    public void EnsureDir() => Directory.CreateDirectory(Dir);

    /// <summary>
    /// Beim App-Start: alte request.lua/response.json löschen. Eine liegengebliebene Anfrage würde sonst von einer frisch
    /// gestarteten Bridge (&lt; 0.3.1) ausgeführt – am 06.12. so ein Absturz-Testaufruf bei jedem Spielstart.
    /// </summary>
    public void ClearStale()
    {
        foreach (var name in new[] { "request.lua", "request.lua.tmp", "response.json" })
            try { File.Delete(Path.Combine(Dir, name)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public BridgeHeartbeat? ReadHeartbeat()
    {
        var file = Path.Combine(Dir, "heartbeat.json");
        if (!File.Exists(file)) return null;
        try
        {
            using var doc = JsonDocument.Parse(ReadShared(file));
            var r = doc.RootElement;
            return new BridgeHeartbeat(
                Str(r, "version"),
                Long(r, "time"),
                r.TryGetProperty("clock", out var c) && c.TryGetDouble(out var cd) ? cd : 0,
                Long(r, "tick"),
                (int)Long(r, "starts"),
                Str(r, "lastId"),
                Str(r, "lastError"),
                File.GetLastWriteTime(file),
                Str(r, "mode"));
        }
        catch { return null; } // gerade im Schreiben
    }

    /// <summary>Führt Lua-Code im Spiel aus. Rückgabewerte per "return" im Code.</summary>
    public async Task<BridgeResponse> EvalAsync(string code, TimeSpan timeout, CancellationToken ct = default)
    {
        var hb = ReadHeartbeat();
        if (hb is null || !hb.Alive)
            throw new InvalidOperationException(hb is null
                ? "Lua-Bridge nicht verbunden: kein Heartbeat. Ist der Bridge-Mod installiert und ein Spielstand geladen?"
                : $"Lua-Bridge nicht verbunden: letzter Heartbeat vor {hb.Age.TotalSeconds:0} s (Hauptmenü oder Spiel pausiert?).");

        await _lock.WaitAsync(ct);
        try
        {
            EnsureDir();
            var id = Interlocked.Increment(ref _nextId);
            var req = Path.Combine(Dir, "request.lua");
            var tmp = req + ".tmp";
            await File.WriteAllTextAsync(tmp, $"--id={id}\n{code}\n", ct);
            File.Move(tmp, req, overwrite: true);

            var resp = Path.Combine(Dir, "response.json");
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < timeout)
            {
                await Task.Delay(40, ct);
                if (!File.Exists(resp)) continue;
                string text;
                try { text = ReadShared(resp); } catch (IOException) { continue; }
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    var r = doc.RootElement;
                    if (Long(r, "id") != id) continue;
                    return new BridgeResponse(
                        id,
                        r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True,
                        r.TryGetProperty("result", out var res) ? res.Clone() : null,
                        Str(r, "error"),
                        (int)Long(r, "ms"),
                        sw.Elapsed.TotalMilliseconds);
                }
                catch (JsonException) { /* halb geschrieben */ }
            }
            // Unbeantwortete Anfrage nicht liegen lassen: sonst führt eine später startende Bridge sie noch aus
            try
            {
                if (File.Exists(req) && ReadShared(req).StartsWith($"--id={id}\n", StringComparison.Ordinal)) File.Delete(req);
            }
            catch (IOException) { }
            throw new TimeoutException($"Keine Antwort der Lua-Bridge nach {timeout.TotalSeconds:0.#} s (Spiel pausiert oder Ladebildschirm?).");
        }
        finally { _lock.Release(); }
    }

    private static string ReadShared(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v)
        ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null }
        : null;

    private static long Long(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number
        ? (v.TryGetInt64(out var l) ? l : (long)v.GetDouble())
        : 0;
}
