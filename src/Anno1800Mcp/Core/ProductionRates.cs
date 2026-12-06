using System.Text.Json;

namespace Anno1800Mcp.Core;

/// <summary>
/// Ein Betrieb mit Live-Werten und Raten in t/min (Ausgänge = Produktion, Eingänge = Verbrauch). *Max = bei voller
/// Auslastung: live-Zykluszeit × höchste Produktivität (Grundwert + Steigerung durch Items/Strom), auch wenn pausiert.
/// </summary>
public sealed record FactoryRate(uint Obj, int Guid, double Productivity, double MaxProductivity, double CycleSeconds, bool Paused,
    bool FullOutput, bool NoWarehouse,
    List<(int Product, double PerMin)> Outputs, List<(int Product, double PerMin)> Inputs,
    List<(int Product, double PerMin)> OutputsMax, List<(int Product, double PerMin)> InputsMax);

/// <summary>Bevölkerungsstufe einer Insel (nur bewohnte Häuser, ohne Blaupausen).</summary>
public sealed record TierRate(int Level, int Houses, int Residents);

public sealed record IslandRates(KnownIsland Island, List<FactoryRate> Factories, List<TierRate> Tiers);

/// <summary>
/// Produktion und Verbrauch einer Insel in t/min. Betriebe: live je Gebäude (Zykluszeit und Produktivität aus dem Spiel,
/// also mit Items/Buffs/Strom) × Mengen je Zyklus aus den Spieldaten. Zusatzprodukte von Items sind nicht enthalten.
/// Bevölkerung: Häuser × Bedarf (NeedInfo.TonsPerHouseMinute = Amount × 60 je Haus). Nur in der aktiven Session (Lua).
/// </summary>
public sealed class ProductionRates(WorldService world, LuaLibrary lua, IslandDirectory islands, GameData data)
{
    public async Task<IslandRates> ReadAsync(string island, CancellationToken ct)
    {
        var (list, _, _) = await islands.GetAsync(false, ct);
        var info = IslandDirectory.Resolve(list, island);
        var snap = await world.GetAsync(TimeSpan.FromSeconds(30), ct);
        var ids = IslandDirectory.ScanTargets(snap, data, info.AreaId);
        if (ids.Count == 0) return new IslandRates(info, [], []);
        var r = await lua.RunJobAsync($"g_McpLib.rates({info.AreaId}, {{{string.Join(",", ids)}}})", TimeSpan.FromSeconds(90), ct);
        if (r.ValueKind != JsonValueKind.Object || r.TryGetProperty("skipped", out _))
            throw new InvalidOperationException($"{info.SessionName} ist nicht die aktive Session. Raten sind nur dort live lesbar.");

        var factories = new List<FactoryRate>();
        foreach (var f in Arr(r, "factories"))
        {
            var guid = f.GetProperty("guid").GetInt32();
            var recipe = data.Factory(guid);
            var cycleMs = Num(f, "cycle");
            var cycle = cycleMs > 0 ? cycleMs / 1000 : recipe?.Cycle ?? 30;
            var paused = Bool(f, "paused");
            var prod = paused ? 0 : Num(f, "prod");
            // Basis + Ausbau deckt nicht alle Boni ab (im großen Spielstand lagen Betriebe darüber) → nie unter dem Ist-Wert
            var maxProd = Math.Max(Math.Max(1, (f.TryGetProperty("base", out _) ? Num(f, "base") : 1) + Num(f, "upg")), Num(f, "prod"));
            double now = prod * 60 / cycle, max = maxProd * 60 / cycle;
            factories.Add(new FactoryRate((uint)f.GetProperty("obj").GetInt64(), guid, Num(f, "prod"), maxProd, cycle, paused, Bool(f, "full"), Bool(f, "noWh"),
                recipe?.Outputs.Select(o => (o.Product, o.Amount * now)).ToList() ?? [],
                recipe?.Inputs.Select(i => (i.Product, i.Amount * now)).ToList() ?? [],
                recipe?.Outputs.Select(o => (o.Product, o.Amount * max)).ToList() ?? [],
                recipe?.Inputs.Select(i => (i.Product, i.Amount * max)).ToList() ?? []));
        }
        var tiers = Arr(r, "residences")
            .Select(h => (Level: h.GetProperty("level").GetInt32(), Residents: (int)Num(h, "residents")))
            .Where(h => h.Level != 0)
            .GroupBy(h => h.Level)
            .Select(g => new TierRate(g.Key, g.Count(), g.Sum(h => h.Residents)))
            .OrderBy(t => t.Level).ToList();
        return new IslandRates(info, factories, tiers);
    }

    /// <summary>Versorgung einer Bedarfsware in einer Stufe: Summe aktuell/maximal (Versorgungs-Gewichte) und Häuser ohne volle Versorgung.</summary>
    public sealed record NeedSupply(int Product, double Current, double Max, int HousesShort);
    public sealed record TierSupply(int Level, int Houses, int Residents, List<NeedSupply> Goods);

    /// <summary>Versorgung je Stufe und Bedarf (Hausmenü-Werte je Wohnhaus, ohne Blaupausen). Nur aktive Session.</summary>
    public async Task<(KnownIsland Island, List<TierSupply> Tiers)> ReadSupplyAsync(string island, CancellationToken ct)
    {
        var (list, _, _) = await islands.GetAsync(false, ct);
        var info = IslandDirectory.Resolve(list, island);
        var snap = await world.GetAsync(TimeSpan.FromSeconds(30), ct);
        var houses = snap.Objects.Where(o => o.AreaId == info.AreaId && (o.Oid >> 48) == 0
                && (data.Template(o.Guid)?.Contains("Residence", StringComparison.Ordinal) ?? false))
            .Select(o => (uint)(o.Oid & 0xFFFFFFFF)).ToList();
        if (houses.Count == 0) return (info, []);
        var levels = data.ResidenceLevels().ToList();
        var needs = "{" + string.Join(",", levels.Select(l => $"[{l}]={{{string.Join(",", data.Needs(l).Select(n => n.Product).Distinct())}}}")) + "}";
        var r = await lua.RunJobAsync($"g_McpLib.supply({info.AreaId}, {{{string.Join(",", houses)}}}, {needs})", TimeSpan.FromSeconds(120), ct);
        if (r.ValueKind != JsonValueKind.Object || r.TryGetProperty("skipped", out _))
            throw new InvalidOperationException($"{info.SessionName} ist nicht die aktive Session. Versorgung ist nur dort live lesbar.");
        var tiers = Arr(r, "tiers").Select(t => new TierSupply(t.GetProperty("level").GetInt32(), (int)Num(t, "houses"), (int)Num(t, "residents"),
                Arr(t, "goods").Select(g => new NeedSupply(g.GetProperty("p").GetInt32(), Num(g, "cur"), Num(g, "max"), (int)Num(g, "short"))).ToList()))
            .Where(t => t.Level != 0).OrderBy(t => t.Level).ToList();
        return (info, tiers);
    }

    /// <summary>Verbrauch einer Stufe in t/min für eine Ware (0, wenn kein Bedarf oder ohne Menge).</summary>
    public double TierConsumption(TierRate t, int product) =>
        data.Needs(t.Level).Where(n => n.Product == product).Sum(n => (n.TonsPerHouseMinute ?? 0) * t.Houses);

    /// <summary>Was eine Stufe erzeugt (PopulationOutputs, Menge in % der Einwohner → Anzahl, z. B. Arbeitskraft).</summary>
    public IEnumerable<(int Product, double Amount)> TierOutputs(TierRate t) =>
        data.PopulationOutputs(t.Level).Select(o => (o.Product, o.Amount / 100.0 * t.Residents));

    private static IEnumerable<JsonElement> Arr(JsonElement e, string p) =>
        e.TryGetProperty(p, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];
    private static double Num(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static bool Bool(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;
}
