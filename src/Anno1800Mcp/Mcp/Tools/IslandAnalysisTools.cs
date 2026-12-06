using System.ComponentModel;
using System.Text.Json;
using Anno1800Mcp.Core;
using Anno1800Mcp.Core.Savegame;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

/// <summary>Insel-Analyse: Versorgung je Stufe, Warenbilanz mit Arbeitskräften, Ruinen.</summary>
[McpServerToolType]
public sealed class IslandAnalysisTools(AppServices services)
{
    private GameData Data => services.GameData;

    private sealed record GoodBalance(int Product, double ProdNow, double ProdMax, double UseFactNow, double UseFactMax, double UsePeople)
    {
        public double BalanceNow => ProdNow - UseFactNow - UsePeople;
        public double BalanceMax => ProdMax - UseFactMax - UsePeople;
    }

    /// <summary>Bilanz je Ware. Bevölkerung: echter Verbrauch aus dem Spielstand (actual), sonst Modell aus den Spieldaten
    /// (Einwohner × Bedarf – überschätzt deutlich und kennt keine pausierten Bedürfnisse).</summary>
    private static Dictionary<int, GoodBalance> Balances(IslandRates r, ProductionRates rates, GameData data,
        IReadOnlyList<ResidenceConsumption>? actual = null)
    {
        var goods = r.Factories.SelectMany(f => f.Outputs.Concat(f.Inputs).Select(x => x.Product))
            .Concat(actual is not null
                ? actual.Where(c => c.PerMin > 0).Select(c => c.Product)
                : r.Tiers.SelectMany(t => data.Needs(t.Level).Where(n => n.TonsPerResidentMinute is > 0).Select(n => n.Product)))
            .ToHashSet();
        return goods.ToDictionary(g => g, g => new GoodBalance(g,
            r.Factories.SelectMany(f => f.Outputs).Where(o => o.Product == g).Sum(o => o.PerMin),
            r.Factories.SelectMany(f => f.OutputsMax).Where(o => o.Product == g).Sum(o => o.PerMin),
            r.Factories.SelectMany(f => f.Inputs).Where(i => i.Product == g).Sum(i => i.PerMin),
            r.Factories.SelectMany(f => f.InputsMax).Where(i => i.Product == g).Sum(i => i.PerMin),
            actual is not null ? actual.Where(c => c.Product == g).Sum(c => c.PerMin) : r.Tiers.Sum(t => rates.TierConsumption(t, g))));
    }

    /// <summary>Echter Verbrauch der Insel aus dem neuesten Spielstand (null, wenn nicht lesbar).</summary>
    private async Task<(IReadOnlyList<ResidenceConsumption>? List, string? Source)> SaveConsumptionAsync(int areaId, CancellationToken ct)
    {
        try
        {
            var d = await services.SaveTrade.GetAsync(null, ct);
            return d.Consumption.ContainsKey(areaId)
                ? (d.ConsumptionOf(areaId), $"Bevölkerungsverbrauch echt aus {Path.GetFileName(d.File)} ({d.Written:HH:mm})")
                : (null, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException) { return (null, null); }
    }

    private async Task<Dictionary<int, (double Amount, double Capacity)>> StockAsync(int areaId, IEnumerable<int> products, CancellationToken ct)
    {
        var result = new Dictionary<int, (double, double)>();
        var list = products.Distinct().ToList();
        if (list.Count == 0) return result;
        try
        {
            var s = await services.Lua.CallAsync($"g_McpLib.storage({areaId}, {{{string.Join(",", list)}}})", TimeSpan.FromSeconds(30), ct);
            if (s.TryGetProperty("goods", out var goods) && goods.ValueKind == JsonValueKind.Array)
                foreach (var g in goods.EnumerateArray())
                    result[g.GetProperty("guid").GetInt32()] = (g.GetProperty("amount").GetDouble(), g.GetProperty("capacity").GetDouble());
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { }
        return result;
    }

    private static object? Stock(Dictionary<int, (double Amount, double Capacity)> stock, int p) =>
        stock.TryGetValue(p, out var s) ? $"{s.Amount:0}/{s.Capacity:0} t" : null;

    [McpServerTool(Name = "island_needs", ReadOnly = true)]
    [Description("Versorgung einer Insel je Bevölkerungsstufe und Bedarf (live, aktive Session): wie gut jede Ware/Dienstleistung "
        + "ankommt (Hausmenü-Werte über alle Häuser), Häuser ohne volle Versorgung, Verbrauch in t/min, Inselbilanz der Ware "
        + "(Produktion − Verbrauch) und Lager. Schlechteste zuerst. Handel, Routen und Speicherstadt sind in der Bilanz nicht enthalten.")]
    public async Task<string> IslandNeeds(
        [Description("Inselname (Teilstring) oder AreaID.")] string island,
        [Description("Nur Bedarfe unter dieser Versorgung (Prozent) zeigen; 100 = alle nicht vollen, 101 = alle.")] double below = 100,
        [Description("Auch Bedürfnisse zeigen, deren Verteilung der Spieler pausiert hat (Spielstand).")] bool includePaused = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"island_needs {island}");
        try
        {
            var (info, tiers) = await services.Rates.ReadSupplyAsync(island, ct);
            var r = await services.Rates.ReadAsync(island, ct);
            var (actual, source) = await SaveConsumptionAsync(info.AreaId, ct);
            var bal = Balances(r, services.Rates, Data, actual);
            bool Paused(int tier, int product) => actual?.FirstOrDefault(c => c.Product == product)?.PausedTiers.Contains(tier) ?? false;
            // Korrektur Modell → echt je Ware: echter Verbrauch / Modell der belieferten Stufen
            double Factor(int product)
            {
                var c = actual?.FirstOrDefault(x => x.Product == product);
                if (c is null || c.PerMin <= 0) return 1;
                var model = tiers.Where(t => c.ProvidedTiers.Contains(t.Level))
                    .Sum(t => services.Rates.TierConsumption(new TierRate(t.Level, t.Houses, t.Residents), product));
                return model > 0 ? c.PerMin / model : 1;
            }
            var stock = await StockAsync(info.AreaId, tiers.SelectMany(t => t.Goods.Select(g => g.Product)), ct);
            var outTiers = tiers.Select(t =>
            {
                var rate = new TierRate(t.Level, t.Houses, t.Residents);
                var needs = t.Goods.Where(g => g.Max > 0)
                    .Where(g => includePaused || !Paused(t.Level, g.Product))
                    .Select(g => (g, pct: Math.Round(g.Current / g.Max * 100, 1)))
                    .Where(x => x.pct < below)
                    .OrderBy(x => x.pct).ThenByDescending(x => x.g.HousesShort)
                    .Select(x => new
                    {
                        need = Data.Name(x.g.Product),
                        guid = x.g.Product,
                        supplyPercent = x.pct,
                        housesShort = x.g.HousesShort,
                        paused = Paused(t.Level, x.g.Product) ? true : (bool?)null,
                        consumptionPerMin = services.Rates.TierConsumption(rate, x.g.Product) is var c and > 0 ? Math.Round(c * Factor(x.g.Product), 3) : (double?)null,
                        islandBalancePerMin = bal.TryGetValue(x.g.Product, out var b) ? Math.Round(b.BalanceNow, 3) : (double?)null,
                        islandBalanceMaxPerMin = bal.TryGetValue(x.g.Product, out var b2) ? Math.Round(b2.BalanceMax, 3) : (double?)null,
                        stock = Stock(stock, x.g.Product),
                    }).ToList();
                var pausedCount = includePaused ? 0 : t.Goods.Count(g => g.Max > 0 && Paused(t.Level, g.Product));
                return new { tier = Data.Name(t.Level), houses = t.Houses, residents = t.Residents,
                    pausedHidden = pausedCount > 0 ? pausedCount : (int?)null, needs };
            }).ToList();
            return ToolJson.Serialize(new
            {
                island = info.Label,
                areaId = info.AreaId,
                tiers = outTiers,
                consumptionSource = source ?? "Bevölkerungsverbrauch geschätzt (Modell, überschätzt deutlich) – Spielstand nicht lesbar",
                note = "supplyPercent = Summe der Versorgung aller Häuser / Summe des Höchstwerts (Hausmenü). consumptionPerMin je Stufe = "
                    + "Modell, korrigiert mit dem echten Inselverbrauch der Ware (bei pausierten Stufen: Schätzung, was sie verbrauchen würde). "
                    + "Bilanz ohne Handel, Handelsrouten und Speicherstadt; negativ heißt nicht zwingend Mangel, wenn Ware von außen kommt.",
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "island_balance", ReadOnly = true)]
    [Description("Warenbilanz einer Insel in t/min (live, aktive Session): je Ware Produktion (aktuell und bei voller Auslastung), "
        + "Verbrauch durch Betriebe und Bevölkerung, Bilanz und Lager, schlechteste zuerst; dazu Arbeitskräfte je Stufe "
        + "(Angebot aus Einwohnern, Bedarf aller Gebäude laut Unterhalt). Handel, Routen und Speicherstadt sind nicht enthalten.")]
    public async Task<string> IslandBalance(
        [Description("Inselname (Teilstring) oder AreaID.")] string island,
        [Description("Nur Problemwaren (Bilanz < 0 oder Lager unter 10 %). false = alle.")] bool onlyProblems = true,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"island_balance {island}");
        try
        {
            var r = await services.Rates.ReadAsync(island, ct);
            var (actual, source) = await SaveConsumptionAsync(r.Island.AreaId, ct);
            var bal = Balances(r, services.Rates, Data, actual);
            var stock = await StockAsync(r.Island.AreaId, bal.Keys, ct);
            var goods = bal.Values
                .Select(b => (b, s: stock.TryGetValue(b.Product, out var st) ? st : ((double Amount, double Capacity)?)null))
                .Where(x => !onlyProblems || x.b.BalanceNow < -0.005 || (x.s is { Capacity: > 0 } st && st.Amount < st.Capacity * 0.1))
                .OrderBy(x => x.b.BalanceNow)
                .Select(x => new
                {
                    good = Data.Name(x.b.Product),
                    guid = x.b.Product,
                    production = $"{x.b.ProdNow:0.##} (max. {x.b.ProdMax:0.##})",
                    consumption = $"{x.b.UseFactNow + x.b.UsePeople:0.##} (Betriebe {x.b.UseFactNow:0.##}, Bevölkerung {x.b.UsePeople:0.##})",
                    balancePerMin = Math.Round(x.b.BalanceNow, 3),
                    balanceMaxPerMin = Math.Round(x.b.BalanceMax, 3),
                    stock = x.s is { } st2 ? $"{st2.Amount:0}/{st2.Capacity:0} t" : null,
                }).ToList();

            // Arbeitskräfte: Angebot aus Einwohnern, Bedarf aus dem Unterhalt aller Gebäude (pausiert/Blaupause = 0)
            var workforce = r.Tiers.SelectMany(t => services.Rates.TierOutputs(t)).GroupBy(o => o.Product)
                .ToDictionary(g => g.Key, g => g.Sum(o => o.Amount));
            var snap = await services.World.GetAsync(TimeSpan.FromSeconds(30), ct);
            var objs = snap.Objects.Where(o => o.AreaId == r.Island.AreaId && (o.Oid >> 48) == 0).ToList();
            var blueprints = await services.Build.BlueprintOidsAsync(r.Island.AreaId, objs, ct) ?? [];
            var paused = r.Factories.Where(f => f.Paused).Select(f => ((ulong)(uint)r.Island.AreaId << 32) | f.Obj).ToHashSet();
            var demand = new Dictionary<int, double>();
            foreach (var o in objs.Where(o => !blueprints.Contains(o.Oid) && !paused.Contains(o.Oid)))
                foreach (var m in Data.Maintenance(o.Guid).Where(m => workforce.ContainsKey(m.Product) || Data.Name(m.Product).Contains("rbeitskr", StringComparison.Ordinal)))
                    demand[m.Product] = demand.GetValueOrDefault(m.Product) + m.Amount;
            var wf = workforce.Keys.Union(demand.Keys).Select(p => new
            {
                workforce = Data.Name(p),
                available = Math.Round(workforce.GetValueOrDefault(p)),
                needed = Math.Round(demand.GetValueOrDefault(p)),
                balance = Math.Round(workforce.GetValueOrDefault(p) - demand.GetValueOrDefault(p)),
            }).OrderBy(w => w.balance).ToList();

            return ToolJson.Serialize(new
            {
                island = r.Island.Label,
                areaId = r.Island.AreaId,
                unit = "t/min",
                goods,
                workforce = wf,
                consumptionSource = source ?? "Bevölkerungsverbrauch geschätzt (Modell, überschätzt deutlich) – Spielstand nicht lesbar",
                note = "Produktion live (Zykluszeit/Produktivität), ohne Item-Zusatzprodukte. Nicht enthalten: Handel, Handelsrouten "
                    + "(siehe good_flows), Speicherstadt, Arbeitskräfte-Transfer zwischen Inseln. Negative Bilanz ist also nur ein Hinweis.",
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "island_consumption", ReadOnly = true)]
    [Description("Echter Verbrauch der Bewohner einer Insel je Ware in t/min aus dem neuesten Spielstand (Wert des Spiels, auch "
        + "für nicht aktive Sessions), dazu je Ware, welche Bevölkerungsstufen gerade beliefert werden und bei welchen der Spieler "
        + "die Verteilung pausiert hat. Genauer als das Modell in production_rates (Einwohner × Bedarf).")]
    public async Task<string> IslandConsumption(
        [Description("Inselname (Teilstring) oder AreaID.")] string island,
        [Description("Nur diese Ware (Name oder GUID).")] string? good = null,
        [Description("Auch Waren ohne Verbrauch zeigen (z. B. komplett pausiert).")] bool includeZero = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"island_consumption {island}");
        try
        {
            var (islands, _, _) = await services.Islands.GetAsync(false, ct);
            var info = IslandDirectory.Resolve(islands, island);
            int? g = good is null ? null : Data.ResolveProduct(good);
            var d = await services.SaveTrade.GetAsync(null, ct);
            if (!d.Consumption.ContainsKey(info.AreaId))
                throw new InvalidOperationException($"{info.Label}: kein Verbrauch im Spielstand {Path.GetFileName(d.File)}.");
            var list = d.ConsumptionOf(info.AreaId)
                .Where(c => g is null || c.Product == g)
                .Where(c => includeZero || g is not null || c.PerMin > 0)
                .OrderByDescending(c => c.PerMin)
                .Select(c => new
                {
                    good = Data.Name(c.Product),
                    guid = c.Product,
                    perMin = Math.Round(c.PerMin, 2),
                    supplied = c.ProvidedTiers.Count > 0 ? c.ProvidedTiers.Select(Data.Name).ToList() : null,
                    paused = c.PausedTiers.Count > 0 ? c.PausedTiers.Select(Data.Name).ToList() : null,
                }).ToList();
            return ToolJson.Serialize(new
            {
                island = info.Label,
                areaId = info.AreaId,
                source = $"{Path.GetFileName(d.File)}, gespeichert {d.Written:HH:mm}",
                totalPerMin = Math.Round(list.Sum(x => x.perMin), 1),
                goods = list,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "island_ruins")]
    [Description("Findet Ruinen in der aktiven Session wie der Ruinen-Knopf des Spiels (wählt nacheinander jede Ruine aus, die "
        + "Auswahl und evtl. die Kamera ändern sich dabei) und nennt Gebäude, Insel und Lage aus dem Speicher.")]
    public async Task<string> IslandRuins(
        [Description("Höchstzahl Ruinen.")] int max = 200,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", "island_ruins");
        try
        {
            var r = await services.Lua.RunJobAsync($"g_McpLib.ruins({Math.Clamp(max, 1, 1000)})", TimeSpan.FromSeconds(Math.Clamp(max, 1, 1000) * 0.5 + 20), ct);
            var found = r.TryGetProperty("ruins", out var arr) && arr.ValueKind == JsonValueKind.Array ? arr.EnumerateArray().ToList() : [];
            var snap = await services.World.GetAsync(TimeSpan.Zero, ct);
            var byOid = snap.Objects.ToDictionary(o => o.Oid, o => o);
            var (islands, _, _) = await services.Islands.GetAsync(false, ct);
            var list = found.Select(e =>
            {
                var oid = e.GetProperty("oid").GetUInt64();
                byOid.TryGetValue(oid, out var o);
                var guid = e.TryGetProperty("guid", out var g) && g.ValueKind == JsonValueKind.Number ? g.GetInt32() : o?.Guid ?? 0;
                var aid = (int)((oid >> 32) & 0xFFFF);
                return new
                {
                    building = Data.Name(guid),
                    guid,
                    island = islands.FirstOrDefault(i => i.AreaId == aid)?.Label ?? $"Area {aid}",
                    areaId = aid,
                    x = o is null ? (double?)null : Math.Round(o.X, 1),
                    z = o is null ? (double?)null : Math.Round(o.Z, 1),
                    oid,
                };
            }).ToList();
            return ToolJson.Serialize(new
            {
                count = list.Count,
                byIsland = list.GroupBy(x => x.island).ToDictionary(g => g.Key, g => g.Count()),
                ruins = list,
                note = list.Count == 0 ? "Keine Ruine gefunden (oder der Ruinen-Knopf wählt in dieser Session nichts aus)." : null,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }
}
