using System.Diagnostics;

namespace Anno1800Mcp.Core;

public sealed record SaveInfo(string Profile, string File, DateTime LastWrite, long Bytes);

public sealed record GameStatus(
    bool Running,
    int? ProcessId,
    DateTime? StartedAt,
    string? InstallDir,
    bool ExeFound,
    bool BridgeConnected,
    string BridgeState,
    IReadOnlyList<SaveInfo> NewestSaves,
    string? BridgeMode = null,
    string? LuaCrash = null);

/// <summary>Prüft, ob das Spiel läuft und ob die Lua-Bridge Daten liefert.</summary>
public sealed class GameMonitor(AnnoPaths paths, BridgeClient bridge)
{
    private const string ProcessName = "Anno1800";

    // Spiel-Log mitlesen: „LuaExceptionHandler“ = C++-Ausnahme in Lua → danach ticken keine Lua-Threads mehr
    private string? _logFile;
    private long _logPos;
    private string? _luaCrash;

    public GameStatus GetStatus(int newestSaves = 5)
    {
        Process? proc = null;
        try { proc = Process.GetProcessesByName(ProcessName).FirstOrDefault(); } catch { }

        DateTime? started = null;
        try { started = proc?.StartTime; } catch { /* kein Zugriff */ }

        var crash = proc is null ? null : CheckGameLog(started);
        var hb = bridge.ReadHeartbeat();
        var (connected, bridgeState) = ReadBridgeState(hb, crash);
        return new GameStatus(
            proc is not null,
            proc?.Id,
            started,
            paths.InstallDir,
            paths.GameExe is not null && File.Exists(paths.GameExe),
            connected,
            bridgeState,
            ListSaves().Take(newestSaves).ToList(),
            hb?.Alive == true ? hb.Mode ?? "thread" : null,
            crash);
    }

    /// <summary>
    /// Neueste Spiel-Logdatei (dieses Spielstarts) inkrementell lesen und den ersten „LuaExceptionHandler“-Eintrag merken.
    /// Rückgabe z. B. "21:34:13 LUA exception occurred: bad function call", sonst null.
    /// </summary>
    private string? CheckGameLog(DateTime? gameStarted)
    {
        try
        {
            if (!Directory.Exists(paths.LogDir)) return null;
            var newest = new DirectoryInfo(paths.LogDir).EnumerateFiles("Anno1800_LOGFILE_*.log")
                .OrderByDescending(f => f.LastWriteTime).FirstOrDefault();
            if (newest is null || (gameStarted is { } gs && newest.LastWriteTime < gs)) return null;
            if (newest.FullName != _logFile) { _logFile = newest.FullName; _logPos = 0; _luaCrash = null; }
            if (_luaCrash is not null || newest.Length <= _logPos) return _luaCrash;
            using var fs = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(_logPos, SeekOrigin.Begin);
            using var sr = new StreamReader(fs);
            string? line;
            while ((line = sr.ReadLine()) is not null)
            {
                var i = line.IndexOf("LuaExceptionHandler", StringComparison.Ordinal);
                if (i < 0) continue;
                var time = line.Length > 10 && line[0] == '[' ? line[1..9] : "";
                var msg = line[(i + "LuaExceptionHandler".Length)..].TrimStart(':', ' ');
                _luaCrash = $"{time} {msg}".Trim();
                break;
            }
            _logPos = fs.Length;
            return _luaCrash;
        }
        catch (IOException) { return _luaCrash; }
        catch (UnauthorizedAccessException) { return _luaCrash; }
    }

    /// <summary>Alle Spielstände aller Profile, neueste zuerst (accountdata.a7s ausgenommen).</summary>
    public IEnumerable<SaveInfo> ListSaves()
    {
        if (!Directory.Exists(paths.AccountsDir)) return [];
        return Directory.EnumerateFiles(paths.AccountsDir, "*.a7s", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).Equals("accountdata.a7s", StringComparison.OrdinalIgnoreCase))
            .Select(f => new FileInfo(f))
            .Select(fi => new SaveInfo(fi.Directory?.Name ?? "", fi.Name, fi.LastWriteTime, fi.Length))
            .OrderByDescending(s => s.LastWrite);
    }

    private static (bool Connected, string State) ReadBridgeState(BridgeHeartbeat? hb, string? crash)
    {
        var crashNote = crash is null ? "" : $" · Lua-Engine abgestürzt ({crash})";
        if (hb is null) return (false, "kein Heartbeat (Bridge-Mod installiert? Spielstand geladen?)" + crashNote);
        var err = hb.LastError is null ? "" : $", Lua-Fehler: {hb.LastError}";
        if (hb.Alive && hb.Mode == "trigger")
            return (true, $"Notbetrieb v{hb.Version}: Lua-Threads tot, Bridge läuft per Timer-Trigger (Heartbeat vor {hb.Age.TotalSeconds:0.0} s){err}{crashNote}");
        return hb.Alive
            ? (true, $"verbunden v{hb.Version} (Heartbeat vor {hb.Age.TotalSeconds:0.0} s, Tick {hb.Tick}{err}){crashNote}")
            : (false, (crash is null ? $"keine Daten seit {hb.Age:hh\\:mm\\:ss} (Hauptmenü oder pausiert)"
                : $"Lua-Engine abgestürzt ({crash}) – Bridge tot bis Spielneustart") + err);
    }
}
