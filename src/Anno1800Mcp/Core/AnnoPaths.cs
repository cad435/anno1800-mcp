using Microsoft.Win32;

namespace Anno1800Mcp.Core;

/// <summary>Alle Orte, an denen Anno 1800 Daten ablegt.</summary>
public sealed record AnnoPaths(
    string Documents,
    string? InstallDir,
    string ModIoGameDir)
{
    /// <summary>Ubisoft-Connect-Produkt-ID von Anno 1800.</summary>
    public const string UbisoftInstallId = "4553";

    /// <summary>mod.io-Spiel-ID von Anno 1800.</summary>
    public const string ModIoGameId = "4169";

    public string AccountsDir => Path.Combine(Documents, "accounts");
    public string LogDir => Path.Combine(Documents, "log");
    public string ModLoaderLog => Path.Combine(LogDir, "mod-loader.log");
    public string DocumentsModsDir => Path.Combine(Documents, "mods");
    public string? InstallModsDir => InstallDir is null ? null : Path.Combine(InstallDir, "mods");
    public string? GameExe => InstallDir is null ? null : Path.Combine(InstallDir, "Bin", "Win64", "Anno1800.exe");
    public string ModIoStateFile => Path.Combine(ModIoGameDir, "metadata", "state.json");
    public string ModIoModsDir => Path.Combine(ModIoGameDir, "mods");

    /// <summary>Austauschordner für die Lua-Bridge (wird von der Bridge per io.open beschrieben).</summary>
    public string BridgeDir => Path.Combine(Documents, "mcp-bridge");

    public static AnnoPaths Detect()
    {
        var docs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Anno 1800");
        var pub = Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public";
        return new AnnoPaths(docs, FindInstallDir(), Path.Combine(pub, "mod.io", ModIoGameId));
    }

    private static string? FindInstallDir()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\{UbisoftInstallId}");
            if (key?.GetValue("InstallDir") is string dir && dir.Length > 0)
                return Path.GetFullPath(dir.Replace('/', '\\'));
        }
        catch { /* Registry nicht lesbar → unbekannt */ }
        return null;
    }
}
