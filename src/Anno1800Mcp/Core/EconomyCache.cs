using System.Text.Json;
using System.Text.Json.Nodes;

namespace Anno1800Mcp.Core;

/// <summary>
/// Letzter Lua-Scan (Wohnhäuser/Fabriken) je Insel. Lua liest Gebäude nur in der aktiven Session (andere Sessions
/// haben im Spiel eine C++-Ausnahme ausgelöst, siehe mcp_lib.lua), deshalb gelten für die übrigen Inseln die Werte vom
/// letzten Besuch. Ablage: %LOCALAPPDATA%\Anno1800Mcp\economy_cache.json.
/// </summary>
public sealed class EconomyCache
{
    private readonly object _lock = new();
    private readonly Dictionary<int, JsonObject> _byArea = [];

    public string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anno1800Mcp", "economy_cache.json");

    public EconomyCache()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var root = JsonNode.Parse(File.ReadAllText(FilePath))?.AsObject();
            if (root is null) return;
            foreach (var (key, value) in root)
                if (int.TryParse(key, out var aid) && value is JsonObject o) _byArea[aid] = o;
        }
        catch { /* defekter Cache → leer beginnen */ }
    }

    /// <summary>
    /// Ergänzt ein Lua-Scan-Ergebnis (Liste von Areas): live gelesene Areas werden gespeichert, übersprungene
    /// ("skipped") durch den letzten Stand ersetzt (Feld "cachedAt") bzw. als leer mit "noData" markiert.
    /// </summary>
    public JsonElement Merge(JsonElement scan)
    {
        var result = new JsonArray();
        var changed = false;
        if (scan.ValueKind == JsonValueKind.Array)
            foreach (var item in scan.EnumerateArray())
            {
                var node = JsonNode.Parse(item.GetRawText())!.AsObject();
                var aid = node["aid"]!.GetValue<int>();
                if (node["skipped"] is null)
                {
                    var stored = (JsonObject)node.DeepClone();
                    stored["cachedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    lock (_lock) _byArea[aid] = stored;
                    changed = true;
                }
                else
                {
                    var cached = Get(aid);
                    if (cached is not null)
                    {
                        // Metadaten (Name, active …) vom aktuellen Lauf übernehmen, Gebäudewerte aus dem Cache
                        foreach (var key in new[] { "residences", "factories", "objects", "cachedAt" })
                            node[key] = cached[key]?.DeepClone();
                    }
                    else
                    {
                        node["residences"] = new JsonArray();
                        node["factories"] = new JsonArray();
                        node["noData"] = true;
                    }
                    node.Remove("skipped");
                }
                result.Add(node);
            }
        if (changed) Save();
        return JsonDocument.Parse(result.ToJsonString()).RootElement.Clone();
    }

    public JsonObject? Get(int areaId)
    {
        lock (_lock) return _byArea.TryGetValue(areaId, out var o) ? (JsonObject)o.DeepClone() : null;
    }

    public void Store(int areaId, JsonElement scan)
    {
        var node = JsonNode.Parse(scan.GetRawText())!.AsObject();
        node["cachedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        lock (_lock) _byArea[areaId] = node;
        Save();
    }

    private void Save()
    {
        try
        {
            string json;
            lock (_lock)
            {
                var root = new JsonObject();
                foreach (var (aid, o) in _byArea) root[aid.ToString()] = o.DeepClone();
                json = root.ToJsonString();
            }
            File.WriteAllText(FilePath, json);
        }
        catch { /* Cache ist optional */ }
    }
}
