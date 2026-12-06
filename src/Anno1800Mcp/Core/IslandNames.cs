using System.Text.Json;

namespace Anno1800Mcp.Core;

/// <summary>
/// Inselnamen sind per Lua nur in der aktiven Session lesbar. Jeder gesehene Name wird hier gemerkt
/// (%LOCALAPPDATA%\Anno1800Mcp\island_names.json, Schlüssel = AreaID).
/// </summary>
public sealed class IslandNames
{
    private readonly object _lock = new();
    private readonly Dictionary<int, string> _names;

    public string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anno1800Mcp", "island_names.json");

    public IslandNames()
    {
        try
        {
            _names = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Dictionary<int, string>>(File.ReadAllText(FilePath)) ?? []
                : [];
        }
        catch { _names = []; }
    }

    public string? Get(int areaId) { lock (_lock) return _names.TryGetValue(areaId, out var n) ? n : null; }

    public void Remember(int areaId, string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (_lock)
        {
            if (_names.TryGetValue(areaId, out var old) && old == name) return;
            _names[areaId] = name;
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(_names)); } catch { }
        }
    }
}
