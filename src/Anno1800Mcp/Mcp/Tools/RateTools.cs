using System.ComponentModel;
using Anno1800Mcp.Core;
using Anno1800Mcp.Core.Graphs;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

/// <summary>Produktion und Verbrauch in t/min: je Betrieb, je Gebäudetyp und je Bevölkerungsstufe; Live-Kettengraph einer Ware.</summary>
[McpServerToolType]
public sealed class RateTools(AppServices services)
{
    private GameData Data => services.GameData;

    [McpServerTool(Name = "production_rates", ReadOnly = true)]
    [Description("Produktion und Verbrauch in t/min auf einer Insel (aktive Session, live). view: 'buildings' = je Betrieb "
        + "(Produktivität, Zykluszeit, was er erzeugt/verbraucht, *Max = bei voller Auslastung), 'types' = je Gebäudetyp summiert, 'population' = je "
        + "Bevölkerungsstufe (Bedarf in t/min, Arbeitskraft), 'all' = alles. Mit 'product' nur diese Ware plus Bilanz und Lager. "
        + "Betriebe: Zykluszeit und Produktivität aus dem Spiel (mit Items/Strom), Mengen aus den Spieldaten; "
        + "Item-Zusatzprodukte fehlen. Bevölkerung: Häuser × Bedarf (Amount × 60 je Haus und Minute, wie das Spiel; "
        + "pausierte Bedürfnisse zählen hier mit – den echten Verbrauch zeigt island_consumption).")]
    public async Task<string> ProductionRates(
        [Description("Inselname (Teilstring) oder AreaID.")] string island,
        [Description("Ware (GUID oder Name, z. B. 'Arbeitskleidung'). Leer = alle Waren.")] string? product = null,
        [Description("buildings | types | population | all")] string view = "types",
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"production_rates {island} {product} {view}");
        try
        {
            int? p = string.IsNullOrWhiteSpace(product) ? null : Data.ResolveProduct(product);
            view = view.ToLowerInvariant();
            if (view is not ("buildings" or "types" or "population" or "all")) throw new ArgumentException("view: buildings, types, population oder all");
            var r = await services.Rates.ReadAsync(island, ct);

            bool Relevant(FactoryRate f) => p is null || f.Outputs.Any(o => o.Product == p) || f.Inputs.Any(i => i.Product == p);
            Dictionary<string, double> Goods(IEnumerable<(int Product, double PerMin)> list) => list
                .Where(x => p is null || x.Product == p).GroupBy(x => x.Product)
                .ToDictionary(g => Data.Name(g.Key), g => Math.Round(g.Sum(x => x.PerMin), 3));

            object? buildings = view is "buildings" or "all"
                ? r.Factories.Where(Relevant).OrderBy(f => Data.Name(f.Guid)).ThenBy(f => f.Obj).Select(f => new
                {
                    obj = f.Obj,
                    building = Data.Name(f.Guid),
                    productivityPercent = Math.Round(f.Productivity * 100),
                    maxProductivityPercent = Math.Round(f.MaxProductivity * 100),
                    cycleSeconds = Math.Round(f.CycleSeconds, 1),
                    status = Status(f),
                    produces = Goods(f.Outputs),
                    producesMax = Goods(f.OutputsMax),
                    consumes = Goods(f.Inputs),
                    consumesMax = Goods(f.InputsMax),
                }).ToList()
                : null;

            object? types = view is "types" or "all"
                ? r.Factories.Where(Relevant).GroupBy(f => f.Guid).OrderBy(g => Data.Name(g.Key)).Select(g => new
                {
                    building = Data.Name(g.Key),
                    guid = g.Key,
                    count = g.Count(),
                    productivityAvgPercent = Math.Round(g.Average(f => f.Productivity) * 100),
                    produces = Goods(g.SelectMany(f => f.Outputs)),
                    producesMax = Goods(g.SelectMany(f => f.OutputsMax)),
                    consumes = Goods(g.SelectMany(f => f.Inputs)),
                    consumesMax = Goods(g.SelectMany(f => f.InputsMax)),
                    problems = g.Where(f => Status(f) is not null).Select(f => $"{f.Obj}: {Status(f)}").ToList() is { Count: > 0 } pr ? pr : null,
                }).ToList()
                : null;

            object? population = view is "population" or "all"
                ? r.Tiers.Select(t => new
                {
                    tier = Data.Name(t.Level),
                    houses = t.Houses,
                    residents = t.Residents,
                    consumes = Data.Needs(t.Level)
                        .Where(n => (p is null || n.Product == p) && n.TonsPerResidentMinute is > 0)
                        .GroupBy(n => n.Product)
                        .ToDictionary(g => Data.Name(g.Key), g => Math.Round(services.Rates.TierConsumption(t, g.Key), 3)),
                    produces = services.Rates.TierOutputs(t).Where(o => p is null || o.Product == p)
                        .ToDictionary(o => Data.Name(o.Product), o => Math.Round(o.Amount, 1)),
                }).ToList()
                : null;

            object? summary = null;
            if (p is { } prod)
            {
                var made = r.Factories.SelectMany(f => f.Outputs).Where(o => o.Product == prod).Sum(o => o.PerMin);
                var madeMax = r.Factories.SelectMany(f => f.OutputsMax).Where(o => o.Product == prod).Sum(o => o.PerMin);
                var usedFactories = r.Factories.SelectMany(f => f.Inputs).Where(i => i.Product == prod).Sum(i => i.PerMin);
                var usedFactoriesMax = r.Factories.SelectMany(f => f.InputsMax).Where(i => i.Product == prod).Sum(i => i.PerMin);
                var usedPeople = r.Tiers.Sum(t => services.Rates.TierConsumption(t, prod));
                var stock = await StockAsync(r.Island.AreaId, prod, ct);
                summary = new
                {
                    product = Data.Name(prod),
                    productionPerMin = Math.Round(made, 3),
                    productionMaxPerMin = Math.Round(madeMax, 3),
                    consumptionPerMin = Math.Round(usedFactories + usedPeople, 3),
                    consumptionMaxPerMin = Math.Round(usedFactoriesMax + usedPeople, 3),
                    byFactories = Math.Round(usedFactories, 3),
                    byFactoriesMax = Math.Round(usedFactoriesMax, 3),
                    byPopulation = Math.Round(usedPeople, 3),
                    balancePerMin = Math.Round(made - usedFactories - usedPeople, 3),
                    balanceMaxPerMin = Math.Round(madeMax - usedFactoriesMax - usedPeople, 3),
                    storage = stock,
                };
            }

            return ToolJson.Serialize(new
            {
                island = r.Island.Label,
                areaId = r.Island.AreaId,
                unit = "t/min",
                summary,
                types,
                buildings,
                population,
                note = "Betriebe live (Zykluszeit/Produktivität aus dem Spiel), ohne Item-Zusatzprodukte. "
                    + "Bevölkerung aus den Spieldaten; Handel und Routen sind nicht enthalten.",
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "graph_island_chain")]
    [Description("Baut einen Arbeitsgraphen der Produktionskette einer Ware, wie sie auf einer Insel GEBAUT ist (live): Erzeuger-Typen "
        + "mit Anzahl und Produktivität, deren Rohstoffe (Tiefe), Verbraucher (Betriebe und Bevölkerungsstufen). Verbindungen "
        + "tragen t/min (Produktion bzw. Verbrauch), Waren-Knoten den Lagerbestand. Zeigt den Graphen in der App.")]
    public async Task<string> GraphIslandChain(
        [Description("Inselname (Teilstring) oder AreaID.")] string island,
        [Description("Ware (GUID oder Name).")] string product,
        [Description("Wie viele Stufen Rohstoffe aufwärts (1–4).")] int depth = 3,
        [Description("Name des Graphen (Standard: '<Ware> (<Insel>)'). Wird neu aufgebaut.")] string? graph = null,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"graph_island_chain {island} {product}");
        try
        {
            var start = Data.ResolveProduct(product);
            var r = await services.Rates.ReadAsync(island, ct);
            var name = graph ?? $"{Data.Name(start)} ({r.Island.Label})";
            var byType = r.Factories.GroupBy(f => f.Guid).ToDictionary(g => g.Key, g => g.ToList());
            var nodes = new List<GraphNode>();
            var edges = new List<GraphEdge>();
            var goods = new HashSet<int>();
            var typesDone = new HashSet<int>();

            void AddType(int guid, string direction)
            {
                if (!typesDone.Add(guid)) return;
                var list = byType[guid];
                nodes.Add(new GraphNode
                {
                    Id = $"b{guid}", Guid = guid, Label = Data.Name(guid), Value = list.Count,
                    Unit = $"Stk · {Math.Round(list.Average(f => f.Productivity) * 100)} % (max {Math.Round(list.Average(f => f.MaxProductivity) * 100)} %)",
                    Direction = direction, AreaId = r.Island.AreaId,
                    Note = list.Any(f => Status(f) is not null) ? string.Join("; ", list.Where(f => Status(f) is not null).Select(f => $"{f.Obj}: {Status(f)}")) : null,
                });
            }

            // Erzeuger aufwärts
            var frontier = new List<int> { start };
            goods.Add(start);
            for (var level = 0; level < Math.Clamp(depth, 1, 4) && frontier.Count > 0; level++)
            {
                var next = new List<int>();
                foreach (var good in frontier)
                    foreach (var (guid, list) in byType.Where(kv => kv.Value[0].Outputs.Any(o => o.Product == good)))
                    {
                        AddType(guid, "left");
                        edges.Add(Flow($"b{guid}", $"g{good}", list.Sum(f => f.Outputs.Where(o => o.Product == good).Sum(o => o.PerMin)), "Produktion",
                            list.Sum(f => f.OutputsMax.Where(o => o.Product == good).Sum(o => o.PerMin))));
                        foreach (var input in list[0].Inputs.Select(i => i.Product).Distinct())
                        {
                            edges.Add(Flow($"g{input}", $"b{guid}", list.Sum(f => f.Inputs.Where(i => i.Product == input).Sum(i => i.PerMin)), "Verbrauch",
                                list.Sum(f => f.InputsMax.Where(i => i.Product == input).Sum(i => i.PerMin))));
                            if (goods.Add(input)) next.Add(input);
                        }
                    }
                frontier = next;
            }
            // Verbraucher der Ware: Betriebe (die nicht schon Erzeuger sind) und Bevölkerung
            foreach (var (guid, list) in byType.Where(kv => kv.Value[0].Inputs.Any(i => i.Product == start)))
            {
                AddType(guid, "right");
                edges.Add(Flow($"g{start}", $"b{guid}", list.Sum(f => f.Inputs.Where(i => i.Product == start).Sum(i => i.PerMin)), "Verbrauch",
                    list.Sum(f => f.InputsMax.Where(i => i.Product == start).Sum(i => i.PerMin))));
            }
            foreach (var t in r.Tiers)
            {
                var use = services.Rates.TierConsumption(t, start);
                if (use <= 0) continue;
                nodes.Add(new GraphNode
                {
                    Id = $"p{t.Level}", Guid = t.Level, Label = Data.Name(t.Level), Value = t.Residents, Unit = $"Einwohner in {t.Houses} Häusern",
                    Direction = "right", AreaId = r.Island.AreaId,
                });
                edges.Add(Flow($"g{start}", $"p{t.Level}", use, "Bedarf"));
            }
            // Waren mit Lagerbestand
            foreach (var good in goods)
            {
                var stock = await StockAsync(r.Island.AreaId, good, ct);
                nodes.Add(new GraphNode
                {
                    Id = $"g{good}", Guid = good, Label = Data.Name(good), Value = stock?.Amount,
                    Unit = stock is null ? null : $"t im Lager (von {stock.Capacity})", AreaId = r.Island.AreaId,
                });
            }

            var doc = services.Graphs.Update(name, d =>
            {
                d.Nodes.Clear();
                d.Edges.Clear();
                d.Description = $"{Data.Name(start)} auf {r.Island.Label}: was gebaut ist, live in t/min";
                d.Nodes.AddRange(nodes);
                d.Edges.AddRange(edges);
            });
            services.RequestShow("Graph", name);
            var balance = GraphStore.Balance(doc).ToDictionary(kv => kv.Key, kv => kv.Value.In - kv.Value.Out);
            return ToolJson.Serialize(new
            {
                ok = true,
                graph = name,
                nodes = doc.Nodes.Count,
                edges = doc.Edges.Count,
                balancePerMin = balance.Where(b => b.Key.StartsWith('g')).ToDictionary(b => Data.Name(int.Parse(b.Key[1..])), b => Math.Round(b.Value, 3)),
                hint = "graph_view zeigt Zu-/Abgänge je Knoten; Handel/Routen sind nicht enthalten.",
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException or KeyNotFoundException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    private static GraphEdge Flow(string from, string to, double perMin, string label, double? max = null) =>
        new() { From = from, To = to, Value = Math.Round(perMin, 3), Max = max is { } m ? Math.Round(m, 3) : null, Unit = "t/min", Label = label };

    private static string? Status(FactoryRate f) =>
        f.Paused ? "pausiert" : f.FullOutput ? "Ausgang voll" : f.NoWarehouse ? "kein Lager in Reichweite" : null;

    private sealed record Stock(double Amount, double Capacity);

    private async Task<Stock?> StockAsync(int areaId, int product, CancellationToken ct)
    {
        try
        {
            var s = await services.Lua.CallAsync($"g_McpLib.storage({areaId}, {{{product}}})", TimeSpan.FromSeconds(10), ct);
            if (s.TryGetProperty("goods", out var goods) && goods.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var g in goods.EnumerateArray())
                    if (g.GetProperty("guid").GetInt32() == product)
                        return new Stock(g.GetProperty("amount").GetDouble(), g.GetProperty("capacity").GetDouble());
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException) { }
        return null;
    }
}
