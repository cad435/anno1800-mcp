using System.Globalization;
using System.Text.RegularExpressions;

namespace Anno1800Mcp.Core;

public sealed record ModSnapshot(string Name, string Dir, DateTime? RunStartedAt)
{
    public string StateFile => Path.Combine(Dir, "state.json");
    public string LogFile => Path.Combine(Dir, "mod-loader.log");
}

/// <summary>
/// Archiviert mod-loader.log + mod.io state.json bei jedem neuen Mod-Loader-Lauf,
/// weil das Spiel beide Dateien beim Start überschreibt. Ablage: %LOCALAPPDATA%\Anno1800Mcp\modstate\&lt;Laufzeit&gt;.
/// </summary>
public sealed partial class ModSnapshots(AnnoPaths paths)
{
    [GeneratedRegex(@"^\[(?<ts>[^\]]+)\] \[info\] Load mods")]
    private static partial Regex RunStartLine();

    public string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anno1800Mcp", "modstate");

    /// <summary>Legt einen Snapshot an, falls der aktuelle Log-Lauf noch nicht archiviert ist. Gibt ihn zurück, sonst null.</summary>
    public ModSnapshot? CaptureIfNew()
    {
        if (!File.Exists(paths.ModLoaderLog)) return null;
        var (started, complete) = ReadRun(paths.ModLoaderLog);
        if (started is null || !complete) return null; // Lauf noch nicht begonnen oder Mods werden noch geladen

        var name = started.Value.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);
        var dir = Path.Combine(Root, name);
        var snapLog = Path.Combine(dir, "mod-loader.log");
        // Vorhandenen Snapshot nur ersetzen, wenn er unvollständig ist (alte Version hat zu früh archiviert).
        if (Directory.Exists(dir) && File.Exists(snapLog) && ReadRun(snapLog).Complete) return null;

        Directory.CreateDirectory(dir);
        CopyShared(paths.ModLoaderLog, Path.Combine(dir, "mod-loader.log"));
        if (File.Exists(paths.ModIoStateFile)) CopyShared(paths.ModIoStateFile, Path.Combine(dir, "state.json"));
        return new ModSnapshot(name, dir, started);
    }

    /// <summary>Alle Snapshots, neueste zuerst.</summary>
    public IReadOnlyList<ModSnapshot> List()
    {
        if (!Directory.Exists(Root)) return [];
        return Directory.EnumerateDirectories(Root)
            .Select(d => new ModSnapshot(Path.GetFileName(d), d,
                DateTime.TryParseExact(Path.GetFileName(d), "yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var t) ? t : null))
            .OrderByDescending(s => s.Name, StringComparer.Ordinal)
            .ToList();
    }

    public ModSnapshot? Find(string name) => List().FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Beginn des letzten Laufs und ob dieser Lauf mit "Loading complete" abgeschlossen ist.</summary>
    private static (DateTime? Started, bool Complete) ReadRun(string log)
    {
        using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        DateTime? last = null;
        var complete = false;
        while (sr.ReadLine() is { } line)
        {
            var m = RunStartLine().Match(line);
            if (m.Success && DateTime.TryParseExact(m.Groups["ts"].Value, "yyyy-MM-dd HH:mm:ss.fff",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
            {
                last = t;
                complete = false;
            }
            else if (line.Contains("] [info] Loading complete", StringComparison.Ordinal))
            {
                complete = true;
            }
        }
        return (last, complete);
    }

    private static void CopyShared(string src, string dst)
    {
        using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = File.Create(dst);
        input.CopyTo(output);
    }
}
