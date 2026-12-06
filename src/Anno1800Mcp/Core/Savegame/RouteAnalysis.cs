namespace Anno1800Mcp.Core.Savegame;

/// <summary>Fluss einer Ware an einer Station: Plan je Halt (Slots × Menge) und Messung aus der Lieferhistorie.</summary>
public sealed record StationGoodFlow(int Good, bool Loading, int Slots, double PlannedPerStop, int Stops, double AvgPerStop,
    double? PerMin, double? MaxPerMin, double? Utilization);

public sealed record StationFlow(RouteStation Station, int Stops, double? IntervalMin, IReadOnlyList<StationGoodFlow> Goods);

public sealed record RouteFlow(TradeRouteInfo Route, IReadOnlyList<RouteShip> Ships, double? RoundTripMin, IReadOnlyList<StationFlow> Stations)
{
    /// <summary>Auslastung der Route: tatsächlich umgeschlagene / geplante Menge über alle Halte (nur gemessene Stationen).</summary>
    public double? Utilization
    {
        get
        {
            double done = 0, plan = 0;
            foreach (var s in Stations)
                foreach (var g in s.Goods.Where(g => g.Stops > 0))
                {
                    done += g.AvgPerStop * g.Stops;
                    plan += g.PlannedPerStop * g.Stops;
                }
            return plan > 0 ? done / plan : null;
        }
    }
}

/// <summary>
/// Rechnet Routen aus Spielstand-Daten: Plan (Slots × Menge je Halt, begrenzt auf den Laderaum der Schiffe) und Messung
/// (Lieferhistorie je Insel: Halte, Mengen, Zeitabstände). Durchsatz = Menge nach dem ersten Halt / Zeitspanne;
/// Höchstwert = Plan je Halt / mittlerer Halteabstand; Umlaufzeit eines Schiffs ≈ Halteabstand × Schiffe.
/// </summary>
public static class RouteAnalysis
{
    public static RouteFlow Analyse(SaveTradeData data, TradeRouteInfo route)
    {
        var ships = route.ShipIds.Select(id => data.Ships.FirstOrDefault(s => s.MetaId == id)).Where(s => s is not null).Select(s => s!).ToList();
        var stations = new List<StationFlow>();
        double? bestInterval = null; var bestStops = 0;
        foreach (var st in route.Stations)
        {
            var stops = data.History.Where(h => h.RouteId == route.Id && h.AreaId == st.AreaId).OrderBy(h => h.TimeMs).ToList();
            // Halteabstand = Median der letzten (bis zu) 6 Abstände: reagiert nach wenigen Halten auf ein zusätzliches Schiff,
            // statt über die ganze Historie (~2 h) zu mitteln
            var gaps = stops.Zip(stops.Skip(1), (a, b) => (b.TimeMs - a.TimeMs) / 60000.0).TakeLast(6).OrderBy(x => x).ToList();
            double? interval = gaps.Count == 0 ? null
                : gaps.Count % 2 == 1 ? gaps[gaps.Count / 2] : (gaps[gaps.Count / 2 - 1] + gaps[gaps.Count / 2]) / 2;
            if (interval is not null && stops.Count > bestStops) { bestStops = stops.Count; bestInterval = interval; }
            var goods = new List<StationGoodFlow>();
            foreach (var grp in st.Goods.GroupBy(g => (g.Product, g.Loading)))
            {
                var planned = Planned(grp.ToList(), ships);
                var amounts = stops.Select(h => Math.Abs(h.Goods.Where(x => x.Good == grp.Key.Product).Sum(x => x.Amount))).ToList();
                double? perMin = null, max = null, util = null;
                var avg = amounts.Count > 0 ? amounts.Average() : 0;
                if (stops.Count > 1)
                {
                    var span = (stops[^1].TimeMs - stops[0].TimeMs) / 60000.0;
                    if (span > 0)
                    {
                        perMin = amounts.Skip(1).Sum() / span;
                        max = planned / interval!.Value;
                    }
                }
                if (planned > 0 && amounts.Count > 0) util = avg / planned;
                goods.Add(new StationGoodFlow(grp.Key.Product, grp.Key.Loading, grp.Count(), planned, stops.Count, avg, perMin, max, util));
            }
            stations.Add(new StationFlow(st, stops.Count, interval, goods));
        }
        var roundTrip = bestInterval is { } bi && ships.Count > 0 ? bi * ships.Count : (double?)null;
        return new RouteFlow(route, ships, roundTrip, stations);
    }

    /// <summary>Geplante Menge je Halt: Summe der Slot-Aufträge (je höchstens 50 t), je Schiff nur so viele Slots wie es hat;
    /// Mittel über die Schiffe der Route (ohne Schiffsdaten: Summe der Aufträge).</summary>
    private static double Planned(List<RouteGood> slots, List<RouteShip> ships)
    {
        if (ships.Count == 0) return slots.Sum(g => Math.Min(g.Amount, RouteShip.SlotSize));
        // Live-Daten kennen die Slot-Zahl der Schiffe nicht (Slots = 0) → keine Begrenzung
        return ships.Average(s => slots.Where(g => s.Slots == 0 || g.Slot < s.Slots).Sum(g => Math.Min(g.Amount, RouteShip.SlotSize)));
    }
}
