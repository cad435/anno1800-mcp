using System.ComponentModel;
using System.Text.Json;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

/// <summary>High-Level-Lese-Tools: Inseln, Bevölkerung, Lager, Handelsrouten.</summary>
[McpServerToolType]
public sealed class EconomyTools(AppServices services)
{
    private static readonly TimeSpan ScanTimeout = TimeSpan.FromSeconds(60);
    private static readonly SemaphoreSlim ScanLock = new(1, 1);
    private static (DateTime At, JsonElement Data)? _scanCache;

    private GameData Data => services.GameData;

    private Task<JsonElement> ScanOwnAsync(bool refresh, CancellationToken ct) => ScanOwnAsync(services, refresh, ct);

    /// <summary>Alle eigenen Inseln samt Gebäude-Scan (als Lua-Job); Ergebnis 60 s gecacht. Auch von FinanceTools genutzt.</summary>
    internal static async Task<JsonElement> ScanOwnAsync(AppServices services, bool refresh, CancellationToken ct)
    {
        var Data = services.GameData;
        await ScanLock.WaitAsync(ct);
        try
        {
            if (!refresh && _scanCache is { } c && DateTime.Now - c.At < TimeSpan.FromSeconds(60)) return c.Data;
            JsonElement data;
            try
            {
                // Mit Hook-DLL: eigene Areas aus dem Inselverzeichnis, nur deren Wohnhäuser/Fabriken lesen
                // (findet auch eigene Siedlungen mit Area-Index ≠ 1, z. B. Enbesa-Hauptinsel).
                var (islands, snap, luaError) = await services.Islands.GetAsync(refresh, ct);
                if (luaError is not null) throw new InvalidOperationException(luaError);
                var own = islands.Where(i => i.Own == true).ToList();
                data = await services.Lua.RunJobAsync($"g_McpLib.scanAreas({IslandDirectory.ScanAreasArgument(own, snap, Data)})", ScanTimeout, ct);
            }
            catch (InvalidOperationException ex) when (!ex.Message.StartsWith("Lua", StringComparison.Ordinal))
            {
                // Ohne Hook-DLL: alter Weg (Kontor-Suche + Objekt-IDs durchprobieren)
                services.Log.Add("MCP", "Inselverzeichnis nicht verfügbar, Rückfall auf scanOwn: " + ex.Message);
                data = await services.Lua.RunJobAsync("g_McpLib.scanOwn()", ScanTimeout, ct);
            }
            // Inseln anderer Sessions: Lua überspringt sie (nur aktive Session lesbar) → Stand vom letzten Besuch
            data = services.Economy.Merge(data);
            _scanCache = (DateTime.Now, data.Clone());
            foreach (var a in Items(data))
                services.IslandNames.Remember(a.GetProperty("aid").GetInt32(), Str(a, "name"));
            return _scanCache.Value.Data;
        }
        finally { ScanLock.Release(); }
    }

    private string IslandLabel(JsonElement a)
    {
        var aid = a.GetProperty("aid").GetInt32();
        var name = Str(a, "name") ?? services.IslandNames.Get(aid);
        return name ?? $"Insel {a.GetProperty("island").GetInt32()} (Session {a.GetProperty("session").GetInt32()})";
    }

    private string SessionLabel(JsonElement a) => a.TryGetProperty("sessionGuid", out var g) && g.ValueKind == JsonValueKind.Number
        ? Data.Name(g.GetInt32()) : "?";

    [McpServerTool(Name = "islands_overview", ReadOnly = true)]
    [Description("Übersicht aller eigenen Inseln über alle Sessions: Einwohner je Bevölkerungsstufe, Zufriedenheit, "
        + "Produktionsgebäude mit Produktivität und Problemen (Ausgangslager voll, kein Lagerhaus in Reichweite, fehlende "
        + "Fruchtbarkeit, pausiert). Scannt alle Gebäude (dauert einige Sekunden, Ergebnis 60 s gecacht).")]
    public async Task<string> IslandsOverview(
        [Description("Cache ignorieren und neu scannen.")] bool refresh = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", "islands_overview");
        try
        {
            var scan = await ScanOwnAsync(refresh, ct);
            var islands = Items(scan).Select(a =>
            {
                var res = Items(a.GetProperty("residences")).ToList();
                var fac = Items(a.GetProperty("factories")).ToList();
                int residents = res.Sum(r => r.GetProperty("residents").GetInt32());
                int Sum(string p) => fac.Sum(f => f.GetProperty(p).GetInt32());
                int facCount = Sum("count");
                double prodAvg = facCount == 0 ? 0 : fac.Sum(f => f.GetProperty("prodSum").GetDouble()) / facCount;
                return new
                {
                    island = IslandLabel(a),
                    session = SessionLabel(a),
                    areaId = a.GetProperty("aid").GetInt32(),
                    active = a.TryGetProperty("active", out var act) && act.ValueKind == JsonValueKind.True,
                    data = a.TryGetProperty("noData", out _) ? "keine Daten (Session seit Einführung des Caches nicht besucht)"
                        : Str(a, "cachedAt") is { } at && !(a.TryGetProperty("active", out var ac2) && ac2.ValueKind == JsonValueKind.True)
                            ? $"Stand {at} (letzter Besuch der Session)" : "live",
                    residents,
                    houses = res.Sum(r => r.GetProperty("houses").GetInt32()),
                    tiers = res.Where(r => r.GetProperty("houses").GetInt32() > 0)
                        .OrderBy(r => r.GetProperty("level").GetInt32())
                        .Select(r => new
                        {
                            tier = Data.Name(r.GetProperty("level").GetInt32()),
                            houses = r.GetProperty("houses").GetInt32(),
                            residents = r.GetProperty("residents").GetInt32(),
                            capacity = r.GetProperty("max").GetInt32(),
                            happinessAvg = Math.Round(r.GetProperty("happinessSum").GetDouble() / r.GetProperty("houses").GetInt32(), 1),
                            movingOut = r.GetProperty("movingOut").GetInt32(),
                        }),
                    productionBuildings = facCount,
                    productivityAvgPercent = Math.Round(prodAvg * 100),
                    problems = new
                    {
                        fullOutputStorage = Sum("fullOutput"),
                        noWarehouseInRange = Sum("noWarehouse"),
                        missingFertility = Sum("noFertility"),
                        paused = Sum("paused"),
                    },
                };
            }).OrderByDescending(x => x.residents).ToList();

            return ToolJson.Serialize(new
            {
                islands = islands.Count,
                totalResidents = islands.Sum(i => i.residents),
                note = "Einwohner/Produktion sind nur für die aktive Session live (Spielbeschränkung, siehe 'data'); andere Sessions "
                    + "zeigen den Stand vom letzten Besuch. Inselnamen ebenso.",
                list = islands,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "population_overview", ReadOnly = true)]
    [Description("Bevölkerung je Stufe über alle eigenen Inseln: Häuser, Einwohner, Kapazität, durchschnittliche "
        + "Zufriedenheit, Häuser mit Auszug, dazu die Bedürfnisse der Stufe (aus den Spieldaten). "
        + "Hinweis: Arktis-Stufen (Entdecker, Techniker) haben Wärme statt Zufriedenheit, dort steht 0.")]
    public async Task<string> PopulationOverview(
        [Description("Bedürfnislisten mit ausgeben.")] bool includeNeeds = true,
        [Description("Cache ignorieren und neu scannen.")] bool refresh = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", "population_overview");
        try
        {
            var scan = await ScanOwnAsync(refresh, ct);
            var tiers = Items(scan)
                .SelectMany(a => Items(a.GetProperty("residences")).Select(r => (Island: IslandLabel(a), R: r)))
                .GroupBy(x => x.R.GetProperty("level").GetInt32())
                .Select(g =>
                {
                    int houses = g.Sum(x => x.R.GetProperty("houses").GetInt32());
                    return new
                    {
                        tier = Data.Name(g.Key),
                        guid = g.Key,
                        houses,
                        residents = g.Sum(x => x.R.GetProperty("residents").GetInt32()),
                        capacity = g.Sum(x => x.R.GetProperty("max").GetInt32()),
                        happinessAvg = houses == 0 ? 0 : Math.Round(g.Sum(x => x.R.GetProperty("happinessSum").GetDouble()) / houses, 1),
                        movingOut = g.Sum(x => x.R.GetProperty("movingOut").GetInt32()),
                        movingIn = g.Sum(x => x.R.GetProperty("movingIn").GetInt32()),
                        islands = g.Select(x => new { x.Island, residents = x.R.GetProperty("residents").GetInt32() })
                            .OrderByDescending(x => x.residents),
                        needs = includeNeeds
                            ? Data.Needs(g.Key).Select(n => new { need = Data.Name(n.Product), guid = n.Product, basicNeed = n.SupplyWeight > 0 })
                            : null,
                    };
                })
                .Where(t => t.houses > 0)
                .OrderBy(t => t.guid)
                .ToList();
            return ToolJson.Serialize(new { totalResidents = tiers.Sum(t => t.residents), tiers });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "island_storage", ReadOnly = true)]
    [Description("Lagerbestände einer eigenen Insel: jede Ware mit Bestand, Kapazität, Füllstand und Trend, kritische "
        + "Waren (fast leer/voll) zuerst. Funktioniert nur für Inseln der aktuell offenen Session (Spielbeschränkung).")]
    public async Task<string> IslandStorage(
        [Description("Inselname oder AreaID. Leer = Insel unter der Kamera.")] string? island = null,
        [Description("Nur Waren mit weniger als diesem Füllstand in Prozent ausgeben (0 = alle).")] int belowPercent = 0,
        [Description("Auch Waren zeigen, die auf der Insel weder gebraucht noch produziert werden und nicht auf Lager sind.")] bool allGoods = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"island_storage {island}");
        if (!Data.Loaded) return ToolJson.Serialize(new { ok = false, error = $"Spieldaten fehlen: {Data.FilePath}" });
        try
        {
            int aid;
            if (string.IsNullOrWhiteSpace(island))
                aid = (await services.Lua.CallAsync("g_McpLib.areaId(ts.Area.Current.ID.SessionID, ts.Area.Current.ID.IslandID, ts.Area.Current.ID.AreaIndex)", TimeSpan.FromSeconds(5), ct)).GetInt32();
            else if (!int.TryParse(island, out aid))
            {
                var scan = await ScanOwnAsync(false, ct);
                var match = Items(scan).FirstOrDefault(a => IslandLabel(a).Contains(island, StringComparison.OrdinalIgnoreCase));
                if (match.ValueKind == JsonValueKind.Undefined)
                    return ToolJson.Serialize(new { ok = false, error = $"Insel '{island}' nicht gefunden. islands_overview zeigt alle Namen." });
                aid = match.GetProperty("aid").GetInt32();
            }

            var products = "{" + string.Join(",", Data.Products) + "}";
            var r = await services.Lua.CallAsync($"g_McpLib.storage({aid}, {products})", TimeSpan.FromSeconds(30), ct);
            if (r.TryGetProperty("error", out var err)) return ToolJson.Serialize(new { ok = false, error = err.GetString(), areaId = aid });
            services.IslandNames.Remember(aid, Str(r, "name"));

            // Relevante Waren: Bedürfnisse der dort lebenden Stufen + Ein-/Ausgänge der vorhandenen Fabriken.
            var relevant = new Dictionary<int, string>();
            var islandScan = Items(await ScanOwnAsync(false, ct)).FirstOrDefault(a => a.GetProperty("aid").GetInt32() == aid);
            if (islandScan.ValueKind != JsonValueKind.Undefined)
            {
                foreach (var res in Items(islandScan.GetProperty("residences")))
                    foreach (var n in Data.Needs(res.GetProperty("level").GetInt32()))
                        relevant.TryAdd(n.Product, (n.SupplyWeight > 0 ? "Grundbedarf " : "Luxusbedarf ") + Data.Name(res.GetProperty("level").GetInt32()));
                foreach (var f in Items(islandScan.GetProperty("factories")))
                    if (Data.Factory(f.GetProperty("guid").GetInt32()) is { } fd)
                    {
                        foreach (var i in fd.Inputs) relevant.TryAdd(i.Product, "Rohstoff für " + Data.Name(f.GetProperty("guid").GetInt32()));
                        foreach (var o in fd.Outputs) relevant.TryAdd(o.Product, "Produkt von " + Data.Name(f.GetProperty("guid").GetInt32()));
                    }
            }

            var goods = Items(r.GetProperty("goods"))
                .Where(g => allGoods || relevant.Count == 0 || g.GetProperty("amount").GetInt32() > 0 || relevant.ContainsKey(g.GetProperty("guid").GetInt32()))
                .Select(g =>
            {
                int amount = g.GetProperty("amount").GetInt32(), cap = g.GetProperty("capacity").GetInt32();
                var pct = cap > 0 ? Math.Round(100.0 * amount / cap) : 0;
                return new
                {
                    good = Data.Name(g.GetProperty("guid").GetInt32()),
                    guid = g.GetProperty("guid").GetInt32(),
                    amount,
                    capacity = cap,
                    fillPercent = pct,
                    trend = g.TryGetProperty("trend", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : (double?)null,
                    state = pct <= 10 ? "fast leer" : pct >= 95 ? "voll" : null,
                    why = relevant.TryGetValue(g.GetProperty("guid").GetInt32(), out var w) ? w : null,
                };
            })
            .Where(g => belowPercent <= 0 || g.fillPercent < belowPercent)
            .OrderBy(g => g.state is null).ThenBy(g => g.fillPercent)
            .ToList();

            return ToolJson.Serialize(new
            {
                island = Str(r, "name"),
                areaId = aid,
                population = r.TryGetProperty("population", out var p) ? p.GetInt32() : 0,
                income = r.TryGetProperty("income", out var inc) ? inc.GetInt32() : 0,
                goods,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "trade_route_problems", ReadOnly = true)]
    [Description("Handelsrouten mit aktiven Fehlern und deren Ursachen (keine Schiffe, Lager leer/voll, lange Wartezeit, "
        + "Ware passt nicht, keine Handelsrechte, geladene Ware wird nie entladen …). Geprüft werden nur Routen, die es laut "
        + "neuestem Spielstand gibt (mit Namen); ohne Spielstand alle IDs bis maxRouteId.")]
    public async Task<string> TradeRouteProblems(
        [Description("Höchste Routen-ID, die geprüft wird (nur ohne Spielstand).")] int maxRouteId = 200,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", "trade_route_problems");
        try
        {
            // Nur echte Routen prüfen: Das Spiel liefert für nicht vorhandene IDs ein leeres Objekt mit „keine Schiffe /
            // keine Waren / zu wenige Stationen“ (06.12.: 30 Fehlmeldungen im großen Spielstand).
            Dictionary<int, string>? names = null;
            try { names = (await services.RouteDataAsync(ct)).Routes
                    .Where(x => x.ShipIds.Count > 0 || x.Stations.Any(st => st.Goods.Count > 0))   // leere Reste stehen nicht in der Routenübersicht
                    .ToDictionary(x => x.Id, x => x.Name); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException) { }
            var call = names is { Count: > 0 }
                ? $"g_McpLib.routeProblems(0, {{{string.Join(",", names.Keys)}}})"
                : $"g_McpLib.routeProblems({Math.Clamp(maxRouteId, 1, 2000)})";
            var r = await services.Lua.CallAsync(call, TimeSpan.FromSeconds(30), ct);
            var list = Items(r).Select(x => new
            {
                routeId = x.GetProperty("id").GetInt32(),
                name = names?.GetValueOrDefault(x.GetProperty("id").GetInt32()),
                errors = x.GetProperty("errors").GetInt32(),
                problems = x.TryGetProperty("flags", out var f) && true
                    ? Items(f).Select(e => RouteFlagText(e.GetString())).ToList() : [],
                lostShip = Str(x, "lostShip") is { Length: > 0 } s ? s : null,
            }).ToList();
            return ToolJson.Serialize(new { routesChecked = names?.Count, routesWithProblems = list.Count, routes = list });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    private static string RouteFlagText(string? flag) => flag switch
    {
        "NoShipsActive" => "keine Schiffe zugewiesen",
        "NoGoodsActive" => "keine Waren konfiguriert",
        "NotEnoughStationsActive" => "zu wenige Stationen",
        "AllShipsPausedActive" => "alle Schiffe pausiert",
        "StorageEmptyActive" => "Lager an einer Station leer",
        "StorageFullActive" => "Lager an einer Station voll",
        "LongWaitingTimeActive" => "lange Wartezeit",
        "GoodsDontMatchActive" => "Waren passen nicht zusammen",
        "MismatchingGoodActive" => "Ware wird geladen, aber nirgends gebraucht",
        "NoTradeRightsActive" => "keine Handelsrechte",
        "NoValidPierActive" => "kein gültiger Pier",
        "NotEnoughSlotsErrorActive" => "zu wenige Laderäume",
        "NotEnoughSlotsForShipsErrorActive" => "Schiffe haben zu wenige Laderäume",
        "IslandUnderSiegeActive" => "Insel wird belagert",
        "LoadedGoodNeverUnloadedActive" => "geladene Ware wird nie entladen",
        "UnloadedGoodNeverLoadedActive" => "zu entladende Ware wird nie geladen",
        "ConfiguredGoodNotTradedActive" => "konfigurierte Ware wird nicht transportiert",
        _ => flag ?? "?",
    };

    /// <summary>Lua kodiert leere Tabellen als {} statt [] – beides als (leere) Liste behandeln.</summary>
    private static IEnumerable<JsonElement> Items(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];

    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
