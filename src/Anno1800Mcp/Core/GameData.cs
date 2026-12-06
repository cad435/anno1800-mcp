using System.Text.Json;

namespace Anno1800Mcp.Core;

/// <summary>Bedarf einer Bevölkerungsstufe. Amount = Rohwert aus assets.xml (PopulationInputs).</summary>
public sealed record NeedInfo(int Product, double? SupplyWeight, double? MoneyValue, double? Happiness, double? Amount = null)
{
    /// <summary>
    /// Verbrauch in t/min je Einwohner: Amount × 60 / 10. Ergibt die bekannten Anno-Verhältnisse (2 t/min reichen für
    /// 800 Bauern Fisch, 650 Arbeitskleidung, 600 Schnaps); am Statistik-Fenster des Spiels noch nicht gegengeprüft.
    /// </summary>
    public double? TonsPerResidentMinute => Amount * 6;
    /// <summary>Verbrauch je Wohnhaus in t/min (belegt 06.12.: das Spiel rechnet Amount je HAUS und Sekunde; „je Einwohner × 6“
    /// stimmt nur bei 10 Einwohnern je Haus).</summary>
    public double? TonsPerHouseMinute => Amount * 60;
}

/// <summary>Grundfläche eines Gebäudes in Tiles (ungedreht) + Anno-Designer-Kennung/Icon.</summary>
public sealed record BuildingSize(int W, int H, string? Ident, string? Icon);

/// <summary>
/// Statische Spieldaten aus gamedata.json (erzeugt von tools/extract_gamedata.py aus assets.xml + Texten).
/// Ablage: %LOCALAPPDATA%\Anno1800Mcp\gamedata.json. Fehlt die Datei, liefern alle Abfragen leere Ergebnisse.
/// </summary>
public sealed class GameData
{
    private readonly Dictionary<int, (string? Template, string? Internal, string? De, string? En)> _names = [];
    private readonly Dictionary<int, List<NeedInfo>> _needs = [];
    private readonly Dictionary<int, List<(int Product, double Amount)>> _popOutputs = [];
    private readonly Dictionary<int, List<(int Product, double Amount, double? Inactive)>> _maintenance = [];
    private readonly List<int> _products = [];
    private readonly Dictionary<int, (List<(int Product, double Amount)> Inputs, List<(int Product, double Amount)> Outputs, double? Cycle)> _factories = [];
    private readonly Dictionary<int, BuildingSize> _buildings = [];

    public string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anno1800Mcp", "gamedata.json");

    public bool Loaded { get; private set; }
    public IReadOnlyList<int> Products => _products;

    public GameData() => Load();

    public void Load()
    {
        _names.Clear(); _needs.Clear(); _popOutputs.Clear(); _maintenance.Clear(); _products.Clear(); _factories.Clear(); _buildings.Clear();
        Loaded = false;
        if (!File.Exists(FilePath)) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(FilePath));
        var root = doc.RootElement;
        foreach (var p in root.GetProperty("names").EnumerateObject())
            _names[int.Parse(p.Name)] = (S(p.Value, "t"), S(p.Value, "n"), S(p.Value, "de"), S(p.Value, "en"));
        // Nur echte Lagerwaren (StorageLevel "Building"); ohne Münzen, Einfluss, Arbeitskraft, Elektrizität …
        foreach (var p in root.GetProperty("products").EnumerateObject())
            if (S(p.Value, "storage") == "Building") _products.Add(int.Parse(p.Name));
        foreach (var p in root.GetProperty("population").EnumerateObject())
        {
            var list = new List<NeedInfo>();
            foreach (var n in p.Value.GetProperty("needs").EnumerateArray())
            {
                var prod = D(n, "product");
                if (prod is null) continue;
                list.Add(new NeedInfo((int)prod.Value, D(n, "supplyWeight"), D(n, "moneyValue"), D(n, "happiness"), D(n, "amount")));
            }
            _needs[int.Parse(p.Name)] = list;
            if (p.Value.TryGetProperty("outputs", out var outs) && outs.ValueKind == JsonValueKind.Array)
                _popOutputs[int.Parse(p.Name)] = outs.EnumerateArray().Where(x => D(x, "product") is not null)
                    .Select(x => ((int)D(x, "product")!.Value, D(x, "amount") ?? 0)).ToList();
        }
        foreach (var p in root.GetProperty("factories").EnumerateObject())
        {
            static List<(int, double)> Items(JsonElement e, string prop) => e.TryGetProperty(prop, out var arr) && arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Where(x => D(x, "product") is not null).Select(x => ((int)D(x, "product")!.Value, D(x, "amount") ?? 1)).ToList()
                : [];
            _factories[int.Parse(p.Name)] = (Items(p.Value, "inputs"), Items(p.Value, "outputs"), D(p.Value, "cycle"));
        }
        if (root.TryGetProperty("maintenance", out var maint))
            foreach (var p in maint.EnumerateObject())
                _maintenance[int.Parse(p.Name)] = p.Value.EnumerateArray().Where(x => D(x, "product") is not null)
                    .Select(x => ((int)D(x, "product")!.Value, D(x, "amount") ?? 0, D(x, "inactive"))).ToList();
        // Grundflächen aus den Anno-Designer-Presets (extract_gamedata.py --add-presets)
        if (root.TryGetProperty("buildings", out var buildings))
            foreach (var p in buildings.EnumerateObject())
                _buildings[int.Parse(p.Name)] = new BuildingSize((int)(D(p.Value, "w") ?? 1), (int)(D(p.Value, "h") ?? 1),
                    S(p.Value, "ident"), S(p.Value, "icon"));
        Loaded = true;
    }

    /// <summary>Deutscher Name, sonst englisch, sonst interner Name, sonst die GUID.</summary>
    public string Name(int guid) => _names.TryGetValue(guid, out var n) ? n.De ?? n.En ?? n.Internal ?? guid.ToString() : guid.ToString();

    public string? Template(int guid) => _names.TryGetValue(guid, out var n) ? n.Template : null;

    /// <summary>Interner Name (z. B. "SouthAmerica_Session").</summary>
    public string? InternalName(int guid) => _names.TryGetValue(guid, out var n) ? n.Internal : null;

    /// <summary>Grundfläche in Tiles (ungedreht), null wenn unbekannt.</summary>
    public BuildingSize? Building(int guid) => _buildings.TryGetValue(guid, out var b) ? b : null;

    public int BuildingCount => _buildings.Count;

    /// <summary>Unterhalt eines Gebäudes (Münzen, Arbeitskraft …): Menge aktiv und pausiert (Inactive, sonst wie aktiv).</summary>
    public IReadOnlyList<(int Product, double Amount, double? Inactive)> Maintenance(int guid) => _maintenance.TryGetValue(guid, out var l) ? l : [];

    /// <summary>Was eine Bevölkerungsstufe erzeugt (PopulationOutputs, z. B. Arbeitskraft), Rohwerte aus assets.xml.</summary>
    public IReadOnlyList<(int Product, double Amount)> PopulationOutputs(int level) => _popOutputs.TryGetValue(level, out var l) ? l : [];

    /// <summary>Ware per GUID oder Name (deutsch/englisch/intern). Mehrdeutig/unbekannt → ArgumentException.</summary>
    public int ResolveProduct(string nameOrGuid)
    {
        bool IsProduct(int g) => Template(g) == "Product" || _products.Contains(g);
        if (int.TryParse(nameOrGuid, out var guid))
            return IsProduct(guid) ? guid : throw new ArgumentException($"GUID {guid} ist keine Ware.");
        var hits = _names.Where(kv => IsProduct(kv.Key) && (Eq(kv.Value.De) || Eq(kv.Value.En) || Eq(kv.Value.Internal))).Select(kv => kv.Key).ToList();
        if (hits.Count == 0)   // Einzahl statt Mehrzahl ("Fisch" → "Fische", "Kartoffel" → "Kartoffeln")
            hits = _names.Where(kv => IsProduct(kv.Key) && (Plural(kv.Value.De) || Plural(kv.Value.En))).Select(kv => kv.Key).Distinct().ToList();
        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new ArgumentException($"Keine Ware '{nameOrGuid}'. GUID oder genauen Namen angeben." + Suggest()),
            _ => throw new ArgumentException($"'{nameOrGuid}' ist mehrdeutig: " + string.Join(", ", hits.Take(8).Select(g => $"{g} ({InternalName(g)})"))),
        };
        bool Eq(string? s) => string.Equals(s?.Replace("\u200b", ""), nameOrGuid, StringComparison.OrdinalIgnoreCase);
        bool Plural(string? s) => s?.Replace("\u200b", "") is { } n && n.StartsWith(nameOrGuid, StringComparison.OrdinalIgnoreCase)
            && n.Length - nameOrGuid.Length is 1 or 2 && n[nameOrGuid.Length..].ToLowerInvariant() is "e" or "n" or "en" or "s" or "er";
        string Suggest()
        {
            var near = _names.Where(kv => IsProduct(kv.Key) && (kv.Value.De?.Contains(nameOrGuid, StringComparison.OrdinalIgnoreCase) == true
                    || kv.Value.En?.Contains(nameOrGuid, StringComparison.OrdinalIgnoreCase) == true))
                .Select(kv => $"{kv.Key} ({kv.Value.De ?? kv.Value.En})").Distinct().Take(8).ToList();
            return near.Count > 0 ? " Ähnlich: " + string.Join(", ", near) : "";
        }
    }

    /// <summary>
    /// Baubares Objekt per GUID oder Name (deutsch, englisch oder intern; Groß/klein egal). Gebäude mit Grundfläche und
    /// Straßen (Template "Street"). Mehrdeutig/unbekannt → ArgumentException mit Kandidaten.
    /// </summary>
    public int ResolveBuildable(string nameOrGuid)
    {
        bool Buildable(int g) => _buildings.ContainsKey(g) || Template(g) == "Street";
        if (int.TryParse(nameOrGuid, out var guid))
            return Buildable(guid) ? guid : throw new ArgumentException($"GUID {guid} ist kein baubares Gebäude mit bekannter Grundfläche.");
        var hits = _names.Where(kv => Buildable(kv.Key) && (Eq(kv.Value.De) || Eq(kv.Value.En) || Eq(kv.Value.Internal)))
            .Select(kv => kv.Key).ToList();
        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new ArgumentException($"Kein baubares Gebäude '{nameOrGuid}'. GUID oder genauen Namen angeben."),
            _ => throw new ArgumentException($"'{nameOrGuid}' ist mehrdeutig: " + string.Join(", ", hits.Take(8).Select(g => $"{g} ({InternalName(g)})"))),
        };
        bool Eq(string? s) => string.Equals(s, nameOrGuid, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Alle Namen (GUID, Template, deutsch, englisch).</summary>
    public IEnumerable<(int Guid, string? Template, string? De, string? En)> AllNames() =>
        _names.Select(kv => (kv.Key, kv.Value.Template, kv.Value.De, kv.Value.En));

    /// <summary>Alle Bevölkerungsstufen mit Bedarfsliste (GUIDs).</summary>
    public IEnumerable<int> ResidenceLevels() => _needs.Keys;

    public IReadOnlyList<NeedInfo> Needs(int populationLevel) => _needs.TryGetValue(populationLevel, out var l) ? l : [];

    public (IReadOnlyList<(int Product, double Amount)> Inputs, IReadOnlyList<(int Product, double Amount)> Outputs, double? Cycle)? Factory(int guid)
        => _factories.TryGetValue(guid, out var f) ? (f.Inputs, f.Outputs, f.Cycle) : null;

    /// <summary>Gebäude, die die Ware herstellen (Menge je Zyklus, Zykluszeit in s, falls bekannt).</summary>
    public IEnumerable<(int Building, double Amount, double? Cycle)> ProducersOf(int product) =>
        _factories.Where(f => f.Value.Outputs.Any(o => o.Product == product))
            .Select(f => (f.Key, f.Value.Outputs.First(o => o.Product == product).Amount, f.Value.Cycle));

    /// <summary>Gebäude, die die Ware verarbeiten (Menge je Zyklus, Zykluszeit in s, falls bekannt).</summary>
    public IEnumerable<(int Building, double Amount, double? Cycle)> ConsumersOf(int product) =>
        _factories.Where(f => f.Value.Inputs.Any(i => i.Product == product))
            .Select(f => (f.Key, f.Value.Inputs.First(i => i.Product == product).Amount, f.Value.Cycle));

    /// <summary>Bevölkerungsstufen, die die Ware als Bedürfnis haben.</summary>
    public IEnumerable<(int Level, NeedInfo Need)> PopulationNeeding(int product) =>
        _needs.Where(kv => kv.Value.Any(n => n.Product == product)).Select(kv => (kv.Key, kv.Value.First(n => n.Product == product)));

    private static string? S(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? D(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}
