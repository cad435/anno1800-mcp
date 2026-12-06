using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Anno1800Mcp.Core.Graphs;

/// <summary>
/// Knoten eines Arbeitsgraphen. Bewusst allgemein: der Agent "hangelt" sich durch das Spiel und hält Zusammenhänge fest.
/// Direction zieht den Knoten in der Darstellung in eine Richtung (left = Quelle/Farm, right = Verbraucher).
/// </summary>
public sealed class GraphNode
{
    public required string Id { get; set; }
    public string? Label { get; set; }
    public double? Value { get; set; }
    public string? Unit { get; set; }
    /// <summary>Spiel-GUID (Ware, Gebäude, Bevölkerungsstufe …) – liefert Name und Icon, wenn nicht angegeben.</summary>
    public int? Guid { get; set; }
    /// <summary>Bild: Pfad zu einer PNG-Datei (sonst Icon zur GUID).</summary>
    public string? Icon { get; set; }
    /// <summary>left | right | up | down – Zug in der Darstellung.</summary>
    public string? Direction { get; set; }
    public int? AreaId { get; set; }
    public ulong? Oid { get; set; }
    public string? Note { get; set; }
}

/// <summary>Gerichtete Verbindung: für From ein Abgang, für To ein Zugang.</summary>
public sealed class GraphEdge
{
    public required string From { get; set; }
    public required string To { get; set; }
    public double? Value { get; set; }
    /// <summary>Höchstwert (z. B. Produktion bei voller Auslastung), angezeigt als „(max. …)“.</summary>
    public double? Max { get; set; }
    public string? Unit { get; set; }
    public string? Label { get; set; }

    /// <summary>flow (Warenfluss, zählt in die Bilanz), effect (Wirkung, z. B. Spezialist → Produktivität) oder
    /// recipe (Rezept aus den Spieldaten, Werte je Gebäude) – effect und recipe zählen nicht in die Bilanz.</summary>
    public string? Kind { get; set; }

    [JsonIgnore] public bool IsFlow => Kind is null or "flow";
    [JsonIgnore] public bool IsRecipe => Kind == "recipe";
    [JsonIgnore] public string Key => $"{From}\u0001{To}\u0001{Label}";
}

public sealed class GraphDoc
{
    public required string Name { get; set; }
    public string? Description { get; set; }
    public DateTime Updated { get; set; } = DateTime.Now;
    public List<GraphNode> Nodes { get; set; } = [];
    public List<GraphEdge> Edges { get; set; } = [];
}

/// <summary>Speichert Graphen als JSON (%LOCALAPPDATA%\Anno1800Mcp\graphs\&lt;name&gt;.json) und meldet Änderungen.</summary>
public sealed class GraphStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, GraphDoc> _docs = new(StringComparer.OrdinalIgnoreCase);

    public string Dir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anno1800Mcp", "graphs");

    /// <summary>Graph wurde geändert (Name). Wird außerhalb des UI-Threads ausgelöst.</summary>
    public event Action<string>? Changed;

    public GraphStore()
    {
        Directory.CreateDirectory(Dir);
        foreach (var file in Directory.EnumerateFiles(Dir, "*.json"))
        {
            try
            {
                var doc = JsonSerializer.Deserialize<GraphDoc>(File.ReadAllText(file), Json);
                if (doc is not null) _docs[doc.Name] = doc;
            }
            catch { /* defekte Datei überspringen */ }
        }
    }

    public IReadOnlyList<GraphDoc> List()
    {
        lock (_lock) return _docs.Values.OrderByDescending(d => d.Updated).ToList();
    }

    /// <summary>Kopie eines Graphen (zum Lesen/Zeichnen), null wenn unbekannt.</summary>
    public GraphDoc? Get(string name)
    {
        lock (_lock)
            return _docs.TryGetValue(name, out var d) ? JsonSerializer.Deserialize<GraphDoc>(JsonSerializer.Serialize(d, Json), Json) : null;
    }

    /// <summary>Änderungen anwenden (Knoten/Kanten anlegen oder ändern, entfernen). Legt den Graphen bei Bedarf an.</summary>
    public GraphDoc Update(string name, Action<GraphDoc> change)
    {
        GraphDoc copy;
        lock (_lock)
        {
            if (!_docs.TryGetValue(name, out var doc)) _docs[name] = doc = new GraphDoc { Name = name };
            change(doc);
            doc.Updated = DateTime.Now;
            File.WriteAllText(PathOf(name), JsonSerializer.Serialize(doc, Json));
            copy = JsonSerializer.Deserialize<GraphDoc>(JsonSerializer.Serialize(doc, Json), Json)!;
        }
        Changed?.Invoke(name);
        return copy;
    }

    public bool Delete(string name)
    {
        bool removed;
        lock (_lock)
        {
            removed = _docs.Remove(name);
            if (File.Exists(PathOf(name))) File.Delete(PathOf(name));
        }
        if (removed) Changed?.Invoke(name);
        return removed;
    }

    public string PathOf(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        return Path.Combine(Dir, new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()) + ".json");
    }

    /// <summary>Bilanz je Knoten: Summe der Zugänge (Kanten nach ihm), Abgänge (Kanten von ihm), Differenz.</summary>
    public static Dictionary<string, (double In, double Out, int InCount, int OutCount)> Balance(GraphDoc doc)
    {
        var b = doc.Nodes.ToDictionary(n => n.Id, _ => (In: 0.0, Out: 0.0, InCount: 0, OutCount: 0));
        foreach (var e in doc.Edges.Where(e => e.IsFlow))
        {
            if (b.TryGetValue(e.To, out var t)) b[e.To] = (t.In + (e.Value ?? 0), t.Out, t.InCount + 1, t.OutCount);
            if (b.TryGetValue(e.From, out var f)) b[e.From] = (f.In, f.Out + (e.Value ?? 0), f.InCount, f.OutCount + 1);
        }
        return b;
    }
}
