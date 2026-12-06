using System.ComponentModel;
using System.Text.Json;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

/// <summary>Bilanz: Geld, Einfluss, Forschung – woher es kommt, wohin es geht.</summary>
[McpServerToolType]
public sealed class FinanceTools(AppServices services)
{
    // Reihenfolge wie in assets.xml (InfluenceFeature/InfluenceCategories). Zuordnung zur API-Kategorienummer ungeprüft.
    private static readonly string[] InfluenceCategories = ["Propaganda", "Handel", "Militär", "Optimierung", "Kultur", "Expansion"];

    private static readonly (string Key, string Label)[] MoneyLabels =
    [
        ("PopulationIncome", "Bevölkerung (Steuern)"),
        ("VisitorIncome", "Touristen"),
        ("TradeIncome", "Handel (Verkauf/Kauf)"),
        ("ShareIncome", "Aktien-Dividenden"),
        ("ShareLoosings", "Aktien-Verluste"),
        ("NewspaperIncome", "Zeitung"),
        ("MaintenanceIncome", "Gebäude-Unterhalt"),
        ("SkyscraperMaintenanceIncome", "Wolkenkratzer-Unterhalt"),
        ("RoyalTaxesIncome", "Königliche Steuern"),
        ("TradeShipIncome", "Handelsschiffe (Unterhalt)"),
        ("WarShipIncome", "Kriegsschiffe (Unterhalt)"),
        ("CharterShipIncome", "Charterschiffe"),
    ];

    private static readonly (string Key, string Label)[] InfluenceLabels =
    [
        ("BaseInfluence", "Basis"),
        ("ProfileLevelInfluence", "Profilstufe"),
        ("ResidenceInfluence", "Wohnhäuser"),
        ("CultureInfluence", "Kultur"),
        ("EngineerInfluence", "Ingenieure/Investoren"),
        ("HaciendaInfluence", "Haciendas"),
        ("MonumentEventInfluence", "Monument-Events"),
        ("CharterInfluencePayback", "Charter-Rückzahlung"),
    ];

    [McpServerTool(Name = "finance_balance", ReadOnly = true)]
    [Description("Bilanz des Spielers: Münzen, Forschungspunkte und Einfluss als Kontostand; Geldbilanz pro Minute nach "
        + "Quellen (Bevölkerung, Touristen, Handel …) und Ausgaben (Unterhalt, königliche Steuern, Schiffe …); Einflussquellen "
        + "und Einflussverbrauch je Kategorie; Forschung pro Minute. Optional zusätzlich je Insel und Bevölkerungsstufe "
        + "(Geld-, Forschungs- und Einflussertrag der Wohnhäuser, braucht einen Gebäude-Scan).")]
    public async Task<string> FinanceBalance(
        [Description("Auch Erträge der Wohnhäuser je Insel und Stufe ermitteln (Scan aller Gebäude, einige Sekunden).")] bool perIsland = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"finance_balance perIsland={perIsland}");
        try
        {
            var f = await services.Lua.CallAsync("g_McpLib.finance()", TimeSpan.FromSeconds(15), ct);
            var money = Dict(f, "money");
            var infl = Dict(f, "influence");
            var acc = f.GetProperty("accounts");

            // Bevölkerungseinnahmen liefert die API ohne Argument nicht → als Rest aus der Summe berechnen.
            bool popComputed = false;
            if (!money.ContainsKey("PopulationIncome") && money.TryGetValue("TotalIncome", out var total))
            {
                money["PopulationIncome"] = total - money.Where(kv => kv.Key != "TotalIncome").Sum(kv => kv.Value);
                popComputed = true;
            }

            var lines = MoneyLabels
                .Where(l => money.TryGetValue(l.Key, out var v) && v != 0)
                .Select(l => new { source = l.Label, perMinute = money[l.Key], computed = l.Key == "PopulationIncome" && popComputed ? true : (bool?)null })
                .ToList();

            var spent = Items(f.GetProperty("influenceSpent"))
                .Select(s => (Cat: s.GetProperty("category").GetInt32(), Spent: s.GetProperty("spent").GetDouble()))
                .Where(s => s.Spent != 0)
                .Select(s => new { category = s.Cat < InfluenceCategories.Length ? InfluenceCategories[s.Cat] : $"Kategorie {s.Cat}", categoryId = s.Cat, spent = s.Spent })
                .ToList();

            object? islands = null;
            if (perIsland)
            {
                var scan = await EconomyTools.ScanOwnAsync(services, false, ct);
                islands = Items(scan).Select(a => new
                {
                    island = Str(a, "name") ?? services.IslandNames.Get(a.GetProperty("aid").GetInt32())
                        ?? $"Insel {a.GetProperty("island").GetInt32()} (Session {a.GetProperty("session").GetInt32()})",
                    session = a.TryGetProperty("sessionGuid", out var sg) && sg.ValueKind == JsonValueKind.Number ? services.GameData.Name(sg.GetInt32()) : null,
                    money = Items(a.GetProperty("residences")).Sum(r => Num(r, "money")),
                    research = Items(a.GetProperty("residences")).Sum(r => Num(r, "research")),
                    influence = Items(a.GetProperty("residences")).Sum(r => Num(r, "influence")),
                    tiers = Items(a.GetProperty("residences")).Where(r => Num(r, "houses") > 0).Select(r => new
                    {
                        tier = services.GameData.Name(r.GetProperty("level").GetInt32()),
                        money = Num(r, "money"),
                        research = Num(r, "research"),
                        influence = Num(r, "influence"),
                    }).OrderByDescending(t => t.money),
                }).OrderByDescending(i => i.money).ToList();
            }

            return ToolJson.Serialize(new
            {
                accounts = new
                {
                    coins = Num(acc, "coins"),
                    research = Num(acc, "research"),
                    researchCap = Num(acc, "researchCap"),
                    researchPerMinute = Num(acc, "researchPerMinute"),
                    influenceFree = Num(acc, "influenceFree"),
                    influenceTotal = Num(acc, "influenceTotal"),
                    population = Num(acc, "population"),
                },
                money = new
                {
                    totalPerMinute = money.GetValueOrDefault("TotalIncome"),
                    income = lines.Where(l => l.perMinute > 0).OrderByDescending(l => l.perMinute),
                    expenses = lines.Where(l => l.perMinute < 0).OrderBy(l => l.perMinute),
                    note = popComputed ? "Bevölkerungseinnahmen = Summe minus alle anderen Posten (API liefert den Wert nicht direkt)." : null,
                },
                influence = new
                {
                    total = Num(acc, "influenceTotal"),
                    free = Num(acc, "influenceFree"),
                    sources = InfluenceLabels.Where(l => infl.TryGetValue(l.Key, out var v) && v != 0)
                        .Select(l => new { source = l.Label, amount = infl[l.Key] }),
                    spentPerCategory = spent,
                    gainOnNextProfileLevel = infl.GetValueOrDefault("InfluenceGainOnNextLevel"),
                    note = "Kategorienamen in assets.xml-Reihenfolge zugeordnet (ungeprüft gegen das Einflussmenü).",
                },
                islands,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    private static Dictionary<string, double> Dict(JsonElement e, string prop)
        => e.TryGetProperty(prop, out var o) && o.ValueKind == JsonValueKind.Object
            ? o.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number).ToDictionary(p => p.Name, p => p.Value.GetDouble())
            : [];

    private static IEnumerable<JsonElement> Items(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];

    private static double Num(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
