using System.Text.Json;

namespace Anno1800Mcp.Core;

public sealed record BridgeModState(bool Installed, string? InstalledVersion, string? BundledVersion, string Target)
{
    public bool UpdateAvailable => BundledVersion is not null && InstalledVersion != BundledVersion;
}

/// <summary>Kopiert den mitgelieferten Bridge-Mod nach Documents\Anno 1800\mods (nur auf Knopfdruck in der GUI).</summary>
public sealed class BridgeModInstaller(AnnoPaths paths)
{
    public const string ModFolder = "[MCP] Lua Bridge";

    private string Source => Path.Combine(AppContext.BaseDirectory, "bridge-mod", ModFolder);
    private string Target => Path.Combine(paths.DocumentsModsDir, ModFolder);

    public BridgeModState GetState() => new(
        Directory.Exists(Target),
        ReadVersion(Path.Combine(Target, "modinfo.json")),
        ReadVersion(Path.Combine(Source, "modinfo.json")),
        Target);

    public void Install()
    {
        if (!Directory.Exists(Source)) throw new DirectoryNotFoundException($"Mitgelieferter Mod fehlt: {Source}");
        foreach (var file in Directory.EnumerateFiles(Source, "*", SearchOption.AllDirectories))
        {
            var dst = Path.Combine(Target, Path.GetRelativePath(Source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(file, dst, overwrite: true);
        }
        Directory.CreateDirectory(paths.BridgeDir);
    }

    private static string? ReadVersion(string modinfo)
    {
        if (!File.Exists(modinfo)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(modinfo));
            return doc.RootElement.TryGetProperty("Version", out var v) ? v.GetString() : null;
        }
        catch { return null; }
    }
}
