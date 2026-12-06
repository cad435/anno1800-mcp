using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Anno1800Mcp.Core;

public sealed record ModIoSubscription(
    long Id, string Name, string Version, string? ProfileUrl, string PathOnDisk, long FileSize, bool Installed);

public sealed record LoadedMod(string Name, string Version, string ModId, string Path, long? ModIoId, bool PathExists);

public sealed record ModLoaderRun(DateTime? StartedAt, IReadOnlyList<LoadedMod> Mods, int Warnings, int Errors);

public sealed record LocalMod(string Location, string Folder, string? ModId, string? Name, string? Version);

public sealed record RestoreItem(
    long? ModIoId, string Name, string? Version, string? Url, int SubModCount, bool Installed, string Note);

public sealed record RestorePlan(
    DateTime? ReferenceRun, IReadOnlyList<RestoreItem> Required, IReadOnlyList<RestoreItem> SubscribedButNotLoaded)
{
    public int Missing => Required.Count(r => !r.Installed);
}

/// <summary>
/// Liest, welche Mods abonniert, zuletzt geladen und lokal vorhanden sind, und baut daraus
/// einen Wiederherstellungsplan. Quellen: mod.io state.json, mod-loader.log, Mod-Ordner.
/// </summary>
public sealed partial class ModInventory(AnnoPaths paths, string stateFile, string logFile)
{
    /// <summary>Live-Quellen (aktuelle state.json und mod-loader.log).</summary>
    public ModInventory(AnnoPaths paths) : this(paths, paths.ModIoStateFile, paths.ModLoaderLog) { }

    public string StateFile => stateFile;
    public string LogFile => logFile;

    // [2025-05-25 22:51:38.681] [info] Load <Name> (<Version>, <ModID>) from <Pfad>
    [GeneratedRegex(@"^\[(?<ts>[^\]]+)\] \[info\] Load (?<name>.+?) \((?<ver>[^,()]*), (?<id>[^()]+)\) from (?<path>.+)$")]
    private static partial Regex LoadLine();

    [GeneratedRegex(@"^\[(?<ts>[^\]]+)\] \[info\] Load mods\s*$")]
    private static partial Regex RunStartLine();

    [GeneratedRegex(@"mod\.io\\\d+\\mods\\(?<id>\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ModIoPath();

    public IReadOnlyList<ModIoSubscription> ReadSubscriptions()
    {
        if (!File.Exists(stateFile)) return [];
        using var doc = JsonDocument.Parse(File.ReadAllText(stateFile));
        if (!doc.RootElement.TryGetProperty("Mods", out var mods)) return [];

        var list = new List<ModIoSubscription>();
        foreach (var m in mods.EnumerateArray())
        {
            var id = m.GetProperty("ID").GetInt64();
            var pathOnDisk = Str(m, "PathOnDisk") ?? Path.Combine(paths.ModIoModsDir, id.ToString(CultureInfo.InvariantCulture));
            string name = id.ToString(CultureInfo.InvariantCulture), version = "?";
            string? url = null;
            long size = 0;
            if (m.TryGetProperty("Profile", out var p))
            {
                name = WebUtility.HtmlDecode(Str(p, "name") ?? name);
                url = Str(p, "profile_url");
                if (p.TryGetProperty("modfile", out var f))
                {
                    version = Str(f, "version") ?? version;
                    if (f.TryGetProperty("filesize", out var s) && s.TryGetInt64(out var sz)) size = sz;
                }
            }
            list.Add(new ModIoSubscription(id, name, version, url, pathOnDisk, size, DirHasContent(pathOnDisk)));
        }
        return list;
    }

    /// <summary>Letzter Lauf des Mod-Loaders laut mod-loader.log (die Datei wird bei jedem Start neu geschrieben).</summary>
    public ModLoaderRun? ReadLastRun()
    {
        if (!File.Exists(logFile)) return null;
        DateTime? started = null;
        var mods = new List<LoadedMod>();
        int warnings = 0, errors = 0;

        foreach (var line in ReadShared(logFile))
        {
            if (RunStartLine().Match(line) is { Success: true } start)
            {
                // Falls mehrere LÃ¤ufe in einer Datei stehen, zÃ¤hlt nur der letzte.
                started = ParseTs(start.Groups["ts"].Value);
                mods.Clear();
                warnings = errors = 0;
                continue;
            }
            if (line.Contains("] [warning] ", StringComparison.Ordinal)) { warnings++; continue; }
            if (line.Contains("] [error] ", StringComparison.Ordinal)) { errors++; continue; }

            var m = LoadLine().Match(line);
            if (!m.Success) continue;
            var path = m.Groups["path"].Value.Trim();
            var mio = ModIoPath().Match(path);
            mods.Add(new LoadedMod(
                m.Groups["name"].Value.Trim(),
                m.Groups["ver"].Value.Trim(),
                m.Groups["id"].Value.Trim(),
                path,
                mio.Success ? long.Parse(mio.Groups["id"].Value, CultureInfo.InvariantCulture) : null,
                Directory.Exists(path)));
        }
        return new ModLoaderRun(started, mods, warnings, errors);
    }

    /// <summary>Manuell installierte Mods (Documents\Anno 1800\mods und &lt;install&gt;\mods).</summary>
    public IReadOnlyList<LocalMod> ReadLocalMods()
    {
        var list = new List<LocalMod>();
        foreach (var (location, dir) in new[] { ("Dokumente", paths.DocumentsModsDir), ("Installation", paths.InstallModsDir) })
        {
            if (dir is null || !Directory.Exists(dir)) continue;
            foreach (var folder in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(folder);
                if (name.StartsWith('.')) continue; // .cache u. Ã„.
                var (modId, modName, version) = ReadModInfo(Path.Combine(folder, "modinfo.json"));
                list.Add(new LocalMod(location, name, modId, modName, version));
            }
        }
        return list;
    }

    /// <summary>
    /// Welche Mods mÃ¼ssen wieder her, damit der Stand des letzten Mod-Loader-Laufs erreicht wird?
    /// </summary>
    public RestorePlan BuildRestorePlan()
    {
        var subs = ReadSubscriptions().ToDictionary(s => s.Id);
        var run = ReadLastRun();
        var required = new List<RestoreItem>();
        var loadedIds = new HashSet<long>();

        if (run is not null)
        {
            foreach (var g in run.Mods.Where(m => m.ModIoId is not null).GroupBy(m => m.ModIoId!.Value))
            {
                loadedIds.Add(g.Key);
                subs.TryGetValue(g.Key, out var sub);
                var installed = sub?.Installed ?? g.Any(m => m.PathExists);
                required.Add(new RestoreItem(
                    g.Key,
                    sub?.Name ?? g.First().Name,
                    sub?.Version ?? g.First().Version,
                    sub?.ProfileUrl ?? $"https://mod.io/search/mods/{g.Key}",
                    g.Count(),
                    installed,
                    installed ? "installiert" : "fehlt â†’ im Mod-Browser neu abonnieren/herunterladen"));
            }
            foreach (var m in run.Mods.Where(m => m.ModIoId is null))
            {
                required.Add(new RestoreItem(null, m.Name, m.Version, null, 1, m.PathExists,
                    m.PathExists ? $"lokal: {m.Path}" : $"lokale Mod fehlt: {m.Path}"));
            }
        }

        var notLoaded = subs.Values
            .Where(s => !loadedIds.Contains(s.Id))
            .Select(s => new RestoreItem(s.Id, s.Name, s.Version, s.ProfileUrl, 0, s.Installed,
                "abonniert, beim letzten Start nicht geladen (vermutlich deaktiviert)"))
            .ToList();

        return new RestorePlan(run?.StartedAt, required, notLoaded);
    }

    private static (string? Id, string? Name, string? Version) ReadModInfo(string file)
    {
        if (!File.Exists(file)) return (null, null, null);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var r = doc.RootElement;
            string? name = null;
            if (r.TryGetProperty("ModName", out var n))
            {
                name = n.ValueKind switch
                {
                    JsonValueKind.String => n.GetString(),
                    JsonValueKind.Object => n.TryGetProperty("English", out var en) ? en.GetString()
                        : n.EnumerateObject().Select(p => p.Value.GetString()).FirstOrDefault(),
                    _ => null,
                };
            }
            return (Str(r, "ModID"), name, Str(r, "Version"));
        }
        catch { return (null, null, null); }
    }

    private static string? Str(JsonElement e, string prop)
        => e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool DirHasContent(string dir)
        => Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any();

    private static DateTime? ParseTs(string ts)
        => DateTime.TryParseExact(ts, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>Liest auch, wÃ¤hrend das Spiel die Datei offen hÃ¤lt.</summary>
    private static IEnumerable<string> ReadShared(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        while (sr.ReadLine() is { } line) yield return line;
    }
}
