using System.ComponentModel;
using System.Globalization;
using Anno1800Mcp.Core;
using Anno1800Mcp.Core.Savegame;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

/// <summary>Handelsrouten aus dem neuesten Spielstand: Schiffe, Waren, gemessener Durchsatz, Höchstwert, Auslastung.</summary>
[McpServerToolType]
public sealed class RouteTools(AppServices services)
{
    private GameData Data => services.GameData;
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    [McpServerTool(Name = "trade_routes", ReadOnly = true)]
    [Description("Handelsrouten aus dem neuesten Spielstand (Autosave, alle Sessions): Schiffe (Typ, Laderaum-Slots × Stapelgröße), "
        + "Stationen mit Waren (laden/entladen, Slots), GEMESSENER Durchsatz in t/min aus der Lieferhistorie des Spiels "
        + "(ca. die letzten 2 Stunden), Höchstwert (Plan je Halt / Halteabstand), Auslastung (tatsächlich je Halt / geplant) "
        + "und Umlaufzeit je Schiff. Stand = letzter Autosave (Alter steht dabei).")]
    public async Task<string> TradeRoutes(
        [Description("Nur Routen mit einer Station auf dieser Insel (Name oder AreaID).")] string? island = null,
        [Description("Nur Routen, die diese Ware fahren (Name oder GUID).")] string? good = null,
        [Description("Nur diese Route (ID).")] int? route = null,
        [Description("Auch Geisterrouten ausgeben (ohne Schiffe und ohne Waren; stehen nicht in der Routenübersicht des Spiels).")] bool includeEmpty = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", "trade_routes");
        try
        {
            var data = await services.RouteDataAsync(ct);
            var labels = await Labels(ct);
            int? areaFilter = island is null ? null : IslandDirectory.Resolve((await services.Islands.GetAsync(false, ct)).Item1, island).AreaId;
            int? goodFilter = good is null ? null : Data.ResolveProduct(good);
            static bool Empty(TradeRouteInfo r) => r.ShipIds.Count == 0 && r.Stations.All(s => s.Goods.Count == 0);
            var routes = data.Routes
                .Where(r => route is null || r.Id == route)
                .Where(r => includeEmpty || route is not null || !Empty(r))
                .Where(r => areaFilter is null || r.Stations.Any(s => s.AreaId == areaFilter))
                .Where(r => goodFilter is null || r.Stations.Any(s => s.Goods.Any(g => g.Product == goodFilter)))
                .OrderBy(r => r.Id)
                .Select(r => RouteAnalysis.Analyse(data, r))
                .Select(f => new
                {
                    id = f.Route.Id,
                    name = f.Route.Name,
                    ships = f.Ships.Count > 0 && f.Ships.All(s => s.Guid == 0)
                        ? [$"{f.Ships.Count} Schiff(e)" + (ShipTypes(data, f.Route.Id) is { Length: > 0 } st ? $" ({st})" : "")]
                        : f.Ships.Select(ShipText).ToList(),
                    shipsMissing = f.Route.ShipIds.Count > f.Ships.Count ? f.Route.ShipIds.Count - f.Ships.Count : (int?)null,
                    roundTripMin = Round(f.RoundTripMin),
                    utilizationPercent = f.Utilization is { } u ? Math.Round(u * 100) : (double?)null,
                    stations = f.Stations.Select(s => new
                    {
                        island = Label(labels, s.Station.AreaId),
                        stops = s.Stops,
                        everyMin = Round(s.IntervalMin),
                        goods = s.Goods.Where(g => goodFilter is null || g.Good == goodFilter).Select(g => GoodText(g)).ToList(),
                    }).ToList(),
                })
                .ToList();
            return ToolJson.Serialize(new
            {
                source = Source(data),
                historyMinutes = Math.Round(data.HistoryMinutes),
                count = routes.Count,
                routes,
                note = "t/min gemessen aus der Lieferhistorie (Menge nach dem ersten Halt / Zeitspanne); max. = Plan je Halt / "
                    + "Halteabstand (Median der letzten 6 Halte, ein neues Schiff zeigt sich nach ein paar Halten); Auslastung = Ø umgeschlagen je Halt / Plan je Halt. Wenig Auslastung beim Entladen heißt meist: "
                    + "Ware kommt nicht voll an (Quelle zu schwach) oder Ziel-Lager voll.",
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "good_flows", ReadOnly = true)]
    [Description("Woher kommt eine Ware und wohin geht sie – per Handelsroute (neuester Spielstand, gemessen in t/min): je Insel "
        + "Zugänge (entladen) und Abgänge (geladen) mit Route, Gegenstation(en), t/min (max.) und Auslastung, dazu die Summe je Insel.")]
    public async Task<string> GoodFlows(
        [Description("Ware (Name oder GUID).")] string good,
        [Description("Nur diese Insel (Name oder AreaID).")] string? island = null,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"good_flows {good}");
        try
        {
            var g = Data.ResolveProduct(good);
            var data = await services.RouteDataAsync(ct);
            var labels = await Labels(ct);
            int? areaFilter = island is null ? null : IslandDirectory.Resolve((await services.Islands.GetAsync(false, ct)).Item1, island).AreaId;
            var rows = new List<(int Area, bool In, string Text, double PerMin)>();
            foreach (var r in data.Routes.Where(r => r.Stations.Any(s => s.Goods.Any(x => x.Product == g))))
            {
                var f = RouteAnalysis.Analyse(data, r);
                foreach (var s in f.Stations)
                    foreach (var gf in s.Goods.Where(x => x.Good == g))
                    {
                        var partners = f.Stations.Where(o => o.Station.StationId != s.Station.StationId
                                && o.Goods.Any(x => x.Good == g && x.Loading != gf.Loading))
                            .Select(o => Label(labels, o.Station.AreaId)).Distinct().ToList();
                        var dir = gf.Loading ? "→ " : "← ";
                        rows.Add((s.Station.AreaId, !gf.Loading,
                            $"Route {r.Id} „{r.Name}“ {dir}{string.Join(", ", partners)}: {Rate(gf)}; {f.Ships.Count} Schiff(e)", gf.PerMin ?? 0));
                    }
            }
            var islands = rows.Where(x => areaFilter is null || x.Area == areaFilter).GroupBy(x => x.Area).Select(grp => new
            {
                island = Label(labels, grp.Key),
                inPerMin = Math.Round(grp.Where(x => x.In).Sum(x => x.PerMin), 2),
                outPerMin = Math.Round(grp.Where(x => !x.In).Sum(x => x.PerMin), 2),
                incoming = grp.Where(x => x.In).Select(x => x.Text).ToList(),
                outgoing = grp.Where(x => !x.In).Select(x => x.Text).ToList(),
            }).OrderByDescending(x => x.inPerMin + x.outPerMin).ToList();
            return ToolJson.Serialize(new
            {
                good = Data.Name(g),
                source = Source(data),
                historyMinutes = Math.Round(data.HistoryMinutes),
                islands,
                note = "Nur Handelsrouten (gemessen). Eigene Produktion/Verbrauch: production_rates; Speicherstadt: docklands_trades.",
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "route_capacity", ReadOnly = true)]
    [Description("Rechner: Durchsatz einer Route in t/min aus Laderaum und Umlaufzeit (Hin- und Rückfahrt inkl. Liegezeiten). "
        + "Durchsatz je Schiff = Slots × Stapelgröße / Umlaufzeit. Mit targetPerMin: wie viele Schiffe nötig sind. Mit route: "
        + "Umlaufzeit und Schiffe aus der Messung dieser Route (trade_routes) übernehmen.")]
    public async Task<string> RouteCapacity(
        [Description("Slots, die für die Ware genutzt werden (je Schiff).")] int slots,
        [Description("Umlaufzeit in Minuten (leer, wenn route angegeben ist).")] double? roundTripMinutes = null,
        [Description("Anzahl Schiffe (leer, wenn route angegeben ist: deren Schiffe).")] int? ships = null,
        [Description("Tonnen je Slot (Standard 50; mit Items mehr).")] int stackSize = 50,
        [Description("Ziel-Durchsatz in t/min (berechnet die nötige Schiffszahl).")] double? targetPerMin = null,
        [Description("Routen-ID: Umlaufzeit und Schiffszahl aus der Messung nehmen.")] int? route = null,
        CancellationToken ct = default)
    {
        try
        {
            string? from = null;
            if (route is { } rid)
            {
                var data = await services.RouteDataAsync(ct);
                var r = data.Routes.FirstOrDefault(x => x.Id == rid) ?? throw new ArgumentException($"Route {rid} gibt es nicht.");
                var f = RouteAnalysis.Analyse(data, r);
                roundTripMinutes ??= f.RoundTripMin ?? throw new ArgumentException($"Route {rid}: keine Umlaufzeit messbar (zu wenige Halte in der Historie).");
                ships ??= Math.Max(1, f.Ships.Count);
                from = $"Route {rid} „{r.Name}“: Umlaufzeit {Fmt(roundTripMinutes)} min gemessen, {f.Ships.Count} Schiff(e)";
            }
            if (roundTripMinutes is not > 0) throw new ArgumentException("roundTripMinutes > 0 angeben (oder route).");
            if (slots <= 0 || stackSize <= 0) throw new ArgumentException("slots und stackSize müssen > 0 sein.");
            var n = ships ?? 1;
            var perShip = slots * stackSize / roundTripMinutes.Value;
            return ToolJson.Serialize(new
            {
                formula = $"{slots} Slots × {stackSize} t / {Fmt(roundTripMinutes)} min = {Fmt(perShip)} t/min je Schiff",
                perShipPerMin = Math.Round(perShip, 2),
                ships = n,
                totalPerMin = Math.Round(perShip * n, 2),
                shipsNeeded = targetPerMin is { } t && t > 0 ? (int)Math.Ceiling(t / perShip) : (int?)null,
                target = targetPerMin is { } tt ? $"{Fmt(tt)} t/min → {Math.Ceiling(tt / perShip)} Schiff(e) à {slots} Slots" : null,
                measuredFrom = from,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    private async Task<Dictionary<int, string>> Labels(CancellationToken ct)
    {
        try
        {
            var (islands, _, _) = await services.Islands.GetAsync(false, ct);
            return islands.GroupBy(i => i.AreaId).ToDictionary(g => g.Key, g => g.First().Label);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { return []; }
    }

    private static string Label(Dictionary<int, string> labels, int areaId) => labels.TryGetValue(areaId, out var l) ? l : $"Area {areaId}";

    /// <summary>Schiffstypen einer Route aus der Lieferhistorie (live kennt nur Meta-IDs der Schiffe).</summary>
    private string ShipTypes(SaveTradeData data, int route) =>
        string.Join(", ", data.History.Where(h => h.RouteId == route && h.ShipGuid != 0).Select(h => h.ShipGuid).Distinct().Select(Data.Name));

    private string ShipText(RouteShip s)
    {
        var load = s.Cargo.Where(c => c.Good != 0).GroupBy(c => c.Good)
            .Select(g => $"{g.Sum(c => c.Amount)} t {Data.Name(g.Key)}").ToList();
        return $"{s.Name ?? "?"} ({Data.Name(s.Guid)}, {s.Slots}×{RouteShip.SlotSize} t; geladen: {(load.Count > 0 ? string.Join(", ", load) : "leer")})";
    }

    private object GoodText(StationGoodFlow g) => new
    {
        good = Data.Name(g.Good),
        action = g.Loading ? "laden" : "entladen",
        slots = g.Slots,
        text = $"{(g.Loading ? "laden" : "entladen")} {Rate(g)}",
        perStop = $"Ø {Fmt(g.AvgPerStop)} t je Halt von {Fmt(g.PlannedPerStop)} t geplant",
    };

    private static string Rate(StationGoodFlow g) =>
        (g.PerMin is { } p ? $"{Fmt(p)}t/min" : "keine Messung")
        + (g.MaxPerMin is { } m ? $" (max. {Fmt(m)})" : "")
        + (g.Utilization is { } u ? $", Auslastung {Math.Round(u * 100)} %" : "");

    private static string Source(SaveTradeData d)
    {
        if (d.File == "live") return $"live aus dem Spiel (Speicher, {d.Written:HH:mm:ss})";
        var age = DateTime.Now - d.Written;
        return $"{Path.GetFileName(d.File)} ({Path.GetFileName(Path.GetDirectoryName(d.File))}), gespeichert {d.Written:HH:mm} (vor {Math.Max(0, (int)age.TotalMinutes)} min)";
    }

    private static string Fmt(double? v) => v is null ? "?" : Math.Round(v.Value, v.Value >= 10 ? 1 : 2).ToString(De);
    private static double? Round(double? v) => v is null ? null : Math.Round(v.Value, 1);
}
