using Avalonia.Media.Imaging;

namespace Anno1800Mcp.Views;

/// <summary>
/// Oberflächen-Texturen aus der eigenen Spielinstallation (von GameAssets nach %LOCALAPPDATA%\Anno1800Mcp\ui entpackt).
/// Steuerelemente fragen sie per Name ab; solange sie fehlen, zeichnen sie Ersatzfarben.
/// </summary>
public static class AnnoTextures
{
    private static readonly Dictionary<string, Bitmap> Bitmaps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Texturen neu geladen – Steuerelemente zeichnen sich neu.</summary>
    public static event Action? Changed;

    public static Bitmap? Get(string name) => Bitmaps.TryGetValue(name, out var b) ? b : null;

    /// <summary>Alle PNGs aus dem Ordner laden (Name = Dateiname ohne Endung). Im UI-Thread aufrufen.</summary>
    public static void Load(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*.png"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (Bitmaps.ContainsKey(name)) continue;
            try { Bitmaps[name] = new Bitmap(file); } catch { /* defekte Datei überspringen */ }
        }
        Changed?.Invoke();
    }
}
