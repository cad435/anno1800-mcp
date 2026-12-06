using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

namespace Anno1800Mcp.Core;

/// <summary>
/// Erzeugt gamedata.json aus der eigenen Spielinstallation (C#-Fassung von tools/extract_gamedata.py):
/// Namen (de/en), Waren, Bedürfnisse je Bevölkerungsstufe, Fabriken (Ein-/Ausgänge, Zyklus), Wohnhäuser und
/// Gebäudegrößen aus den .ifo-Dateien der Modelle (BuildBlocker). Läuft nur, wenn sich assets.xml geändert hat.
/// </summary>
public sealed class GameDataBuilder(GameAssets assets, ActivityLog log)
{
    private static readonly HashSet<string> SkipTemplates = ["Text", "Audio", "AudioText", "TextPool", "Icon", "InfoTip", "CharacterNotification"];
    private static readonly string[] SkipPrefixes = ["Action", "Condition", "Quest", "A7_Quest", "Tutorial", "Expedition", "Newspaper",
        "Reward", "Trigger", "AutoCreate", "PreCondition", "ObjectFilter", "Select", "Fake", "StatusQuo", "Switch"];

    /// <summary>Rohdaten eines Assets; null = nicht gesetzt (dann vom Basis-Asset geerbt).</summary>
    private sealed class Raw
    {
        public string? T, N, Region, PopCategory, Model;
        public int? Base, Population;
        public double? Cycle;
        public JsonObject? Product;
        public JsonArray? Needs, PopOutputs, Inputs, Outputs, Workforce, Maintenance;
    }

    /// <summary>gamedata.json neu schreiben, wenn sie fehlt oder zu einer anderen Spielversion gehört. true = neu erzeugt.</summary>
    public bool EnsureUpToDate(string file, string assetsKey)
    {
        var key = "app5:" + assetsKey;   // app5: + Händlernamen der Speicherstadt (Text-Assets ImportTrader_*)
        try
        {
            if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file))?["source"]?.GetValue<string>() == key) return false;
        }
        catch { /* neu erzeugen */ }

        var t0 = DateTime.UtcNow;
        var de = LoadTexts("data/config/gui/texts_german.xml");
        var en = LoadTexts("data/config/gui/texts_english.xml");
        var raw = LoadAssets();
        var result = Build(raw, de, en, key, LoadDefaultCycle());
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, result.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        log.Add("Spieldaten", $"gamedata.json erzeugt: {result["names"]!.AsObject().Count} Namen, {result["factories"]!.AsObject().Count} Fabriken, "
            + $"{result["buildings"]!.AsObject().Count} Gebäudegrößen ({(DateTime.UtcNow - t0).TotalSeconds:0.0} s)");
        return true;
    }

    // ---------------------------------------------------------------- Texte
    private Dictionary<int, string> LoadTexts(string path)
    {
        var texts = new Dictionary<int, string>();
        using var stream = assets.OpenFile(path) ?? throw new FileNotFoundException(path);
        using var xr = XmlReader.Create(stream, new XmlReaderSettings { IgnoreComments = true, IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
        xr.MoveToContent();
        while (!xr.EOF)
        {
            // äußeres <Text> mit <GUID>-Kind; das innere <Text> ist der String
            if (xr.NodeType == XmlNodeType.Element && xr.Name == "Text" && !xr.IsEmptyElement && XNode.ReadFrom(xr) is XElement el)
            {
                if (int.TryParse(el.Element("GUID")?.Value, out var g) && el.Element("Text")?.Value is { Length: > 0 } t) texts[g] = t;
                continue;
            }
            xr.Read();
        }
        return texts;
    }

    // ---------------------------------------------------------------- assets.xml
    private Dictionary<int, Raw> LoadAssets()
    {
        var raw = new Dictionary<int, Raw>();
        using var stream = assets.OpenFile("data/config/export/main/asset/assets.xml") ?? throw new FileNotFoundException("assets.xml");
        using var xr = XmlReader.Create(stream, new XmlReaderSettings { IgnoreComments = true, IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Ignore });
        xr.MoveToContent();
        while (!xr.EOF)
        {
            if (xr.NodeType != XmlNodeType.Element || xr.Name != "Asset" || xr.IsEmptyElement) { xr.Read(); continue; }
            if (XNode.ReadFrom(xr) is not XElement asset) continue;
            var v = asset.Element("Values");
            if (I(v?.Element("Standard")?.Element("GUID")) is not { } guid) continue;
            var r = new Raw { T = asset.Element("Template")?.Value, Base = I(asset.Element("BaseAssetGUID")), N = v!.Element("Standard")?.Element("Name")?.Value };
            if (v.Element("Product") is { } p)
                r.Product = new JsonObject
                {
                    ["category"] = Num(p.Element("ProductCategory")), ["price"] = Num(p.Element("BasePrice")), ["civ"] = Num(p.Element("CivLevel")),
                    ["region"] = p.Element("AssociatedRegion")?.Value, ["storage"] = p.Element("StorageLevel")?.Value,
                };
            if (v.Element("PopulationLevel7") is { } pl)
            {
                r.Needs = Items(pl.Element("PopulationInputs"), ("product", "Product"), ("amount", "Amount"), ("supplyWeight", "SupplyWeight"),
                    ("moneyValue", "MoneyValue"), ("happiness", "HappinessValue"), ("noWeightPop", "NoWeightPopulationCount"));
                r.PopOutputs = Items(pl.Element("PopulationOutputs"), ("product", "Product"), ("amount", "Amount"));
                r.PopCategory = pl.Element("CategoryIcon")?.Value;
            }
            if (v.Element("FactoryBase") is { } fb)
            {
                r.Inputs = Items(fb.Element("FactoryInputs"), ("product", "Product"), ("amount", "Amount"));
                r.Outputs = Items(fb.Element("FactoryOutputs"), ("product", "Product"), ("amount", "Amount"));
                r.Cycle = D(fb.Element("CycleTime"));
            }
            if (v.Element("Building") is { } b) r.Region = b.Element("AssociatedRegions")?.Value;
            if (v.Element("Residence7") is { } res) r.Population = I(res.Element("PopulationLevel7"));
            if (v.Element("WorkforceConsumer") is { } wc) r.Workforce = Items(wc.Element("Consumption"), ("workforce", "Workforce"), ("amount", "Amount"));
            if (v.Element("Maintenance")?.Element("Maintenances") is { } mt)
                r.Maintenance = Items(mt, ("product", "Product"), ("amount", "Amount"), ("inactive", "InactiveAmount"));
            r.Model = v.Element("Object")?.Element("Variations")?.Element("Item")?.Element("Filename")?.Value;
            raw[guid] = r;
        }
        return raw;
    }

    // ---------------------------------------------------------------- Zusammenbauen (mit Vererbung über BaseAssetGUID)
    private JsonObject Build(Dictionary<int, Raw> raw, Dictionary<int, string> de, Dictionary<int, string> en, string key, double? defaultCycle)
    {
        T? Resolve<T>(int guid, Func<Raw, T?> get) where T : class
        {
            for (var (g, depth) = ((int?)guid, 0); g is { } x && depth < 20 && raw.TryGetValue(x, out var r); g = r.Base, depth++)
                if (get(r) is { } v) return v;
            return null;
        }
        double? ResolveNum(int guid, Func<Raw, double?> get)
        {
            for (var (g, depth) = ((int?)guid, 0); g is { } x && depth < 20 && raw.TryGetValue(x, out var r); g = r.Base, depth++)
                if (get(r) is { } v) return v;
            return null;
        }

        JsonObject names = [], products = [], population = [], factories = [], residences = [], buildings = [], maintenance = [];
        var sizeCache = new Dictionary<string, (int W, int H)?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (guid, r) in raw)
        {
            var id = guid.ToString(CultureInfo.InvariantCulture);
            var t = Resolve(guid, x => x.T);
            de.TryGetValue(guid, out var tDe);
            en.TryGetValue(guid, out var tEn);
            if (t is not null && !SkipTemplates.Contains(t) && !SkipPrefixes.Any(t.StartsWith) && (tDe ?? tEn) is not null)
                names[id] = new JsonObject { ["t"] = t, ["n"] = r.N, ["de"] = tDe, ["en"] = tEn };
            // Speicherstadt-Verträge nennen den Händler über die Text-GUID seines Namens (ImportTrader_xx_Name)
            else if (t == "Text" && r.N?.StartsWith("ImportTrader", StringComparison.Ordinal) == true && (tDe ?? tEn) is not null)
                names[id] = new JsonObject { ["t"] = "DocklandsTrader", ["n"] = r.N, ["de"] = tDe, ["en"] = tEn };
            if ((t == "Product" || r.Product is not null) && Resolve(guid, x => x.Product) is { } pr)
                products[id] = pr.DeepClone();
            if (t?.StartsWith("PopulationLevel", StringComparison.Ordinal) == true && Resolve(guid, x => x.Needs) is { } needs)
                population[id] = new JsonObject
                {
                    ["needs"] = needs.DeepClone(), ["outputs"] = Resolve(guid, x => x.PopOutputs)?.DeepClone(),
                    ["category"] = Resolve(guid, x => x.PopCategory),
                };
            if (Resolve(guid, x => x.Outputs) is { } outs)
                factories[id] = new JsonObject
                {
                    ["t"] = t, ["inputs"] = (Resolve(guid, x => x.Inputs) ?? []).DeepClone(), ["outputs"] = outs.DeepClone(),
                    ["cycle"] = ResolveNum(guid, x => x.Cycle) ?? defaultCycle,
                    ["cycleDefault"] = ResolveNum(guid, x => x.Cycle) is null && defaultCycle is not null ? true : null,
                    ["region"] = Resolve(guid, x => x.Region),
                    ["workforce"] = Resolve(guid, x => x.Workforce)?.DeepClone(),
                };
            if (Resolve(guid, x => x.Maintenance) is { Count: > 0 } mts) maintenance[id] = mts.DeepClone();
            if (ResolveNum(guid, x => x.Population) is { } popLevel && t?.Contains("Residence", StringComparison.Ordinal) == true)
                residences[id] = new JsonObject { ["population"] = (int)popLevel };
            // Grundfläche aus der .ifo des Modells (BuildBlocker)
            if (Resolve(guid, x => x.Model) is { } model && model.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
            {
                if (!sizeCache.TryGetValue(model, out var size)) sizeCache[model] = size = ReadBuildBlocker(model[..^4] + ".ifo");
                if (size is { } s)
                    buildings[id] = new JsonObject
                    {
                        ["w"] = s.W, ["h"] = s.H, ["ident"] = r.N,
                        ["icon"] = assets.IconPathOf(guid) is { } icon ? Path.GetFileNameWithoutExtension(icon) : null,
                    };
            }
        }
        return new JsonObject
        {
            ["source"] = key, ["names"] = names, ["products"] = products, ["population"] = population,
            ["factories"] = factories, ["residences"] = residences, ["buildings"] = buildings, ["maintenance"] = maintenance,
        };
    }

    /// <summary>Vorgabe-Zykluszeit (s) aus properties.xml (DefaultValues/FactoryBase/CycleTime), gilt für Betriebe ohne eigenen Wert.</summary>
    private double? LoadDefaultCycle()
    {
        try
        {
            using var stream = assets.OpenFile("data/config/export/main/asset/properties.xml");
            if (stream is null) return null;
            var doc = XDocument.Load(stream);
            return doc.Descendants("FactoryBase").Where(f => f.Parent?.Name.LocalName == "DefaultValues")
                .Select(f => D(f.Element("CycleTime"))).FirstOrDefault(c => c is not null);
        }
        catch (Exception ex)
        {
            log.Add("Spieldaten", "Vorgabe-Zykluszeit nicht lesbar: " + ex.Message);
            return null;
        }
    }

    /// <summary>BuildBlocker-Polygon aus einer .ifo → Breite/Tiefe in Tiles; null, wenn keins.</summary>
    private (int W, int H)? ReadBuildBlocker(string ifoPath)
    {
        try
        {
            using var stream = assets.OpenFile(ifoPath);
            if (stream is null) return null;
            var doc = XDocument.Load(stream);
            var pts = doc.Descendants("BuildBlocker").FirstOrDefault()?.Elements("Position")
                .Select(p => (X: D(p.Element("xf")), Z: D(p.Element("zf")))).Where(p => p.X is not null && p.Z is not null).ToList();
            if (pts is null || pts.Count < 2) return null;
            var w = (int)Math.Round(pts.Max(p => p.X!.Value) - pts.Min(p => p.X!.Value));
            var h = (int)Math.Round(pts.Max(p => p.Z!.Value) - pts.Min(p => p.Z!.Value));
            return w > 0 && h > 0 ? (w, h) : null;
        }
        catch { return null; }
    }

    // ---------------------------------------------------------------- Hilfen
    private static int? I(XElement? e) => int.TryParse(e?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static double? D(XElement? e) => double.TryParse(e?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    /// <summary>Zahl als JSON (ganzzahlig, wenn möglich), wie im Python-Original.</summary>
    private static JsonNode? Num(XElement? e) => D(e) is { } d ? (d == Math.Floor(d) && Math.Abs(d) < 1e15 ? JsonValue.Create((long)d) : JsonValue.Create(d)) : null;

    private static JsonArray? Items(XElement? list, params (string Key, string Element)[] fields)
    {
        if (list is null) return null;
        var arr = new JsonArray();
        foreach (var item in list.Elements("Item"))
        {
            var o = new JsonObject();
            foreach (var (k, el) in fields) o[k] = Num(item.Element(el));
            arr.Add(o);
        }
        return arr;
    }
}
