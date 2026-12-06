namespace Anno1800Mcp.Core.Savegame;

/// <summary>Ein Slot-Auftrag einer Station: Ware, Menge, Laden (true) oder Entladen (false), Slot-Index.</summary>
public sealed record RouteGood(int Product, int Amount, bool Loading, int Slot);
public sealed record RouteStation(int StationId, int AreaId, IReadOnlyList<RouteGood> Goods);
public sealed record TradeRouteInfo(int Id, string Name, IReadOnlyList<long> ShipIds, IReadOnlyList<RouteStation> Stations);

/// <summary>Routen-Schiff: Meta-ID (wie in der Route), Schiffstyp, Name, Route, Ladung je Laderaum-Slot (Ware, Menge;
/// leerer Slot = (0, 0)). Im Spielstand ist ProductStackSize die MENGE im Slot, nicht das Fassungsvermögen.</summary>
public sealed record RouteShip(long MetaId, int Guid, string? Name, int RouteId, IReadOnlyList<(int Good, int Amount)> Cargo,
    float SpeedFactor, int SessionIndex)
{
    /// <summary>Fassungsvermögen je Slot (Anno-Standard; Items können es erhöhen – dann zeigt die Messung mehr als 50 je Slot).</summary>
    public const int SlotSize = 50;
    public int Slots => Cargo.Count;
    public int Capacity => Slots * SlotSize;
    public int Loaded => Cargo.Sum(c => c.Amount);
}

/// <summary>Ein Eintrag der Lieferhistorie einer Insel: Schiff (Typ) einer Route hat zu ExecutionTime (ms Spielzeit) Waren
/// umgeschlagen; Amount &gt; 0 = auf der Insel abgeladen, &lt; 0 = von der Insel geladen.</summary>
public sealed record RouteHistoryEntry(int AreaId, int RouteId, string? RouteName, long TimeMs, int ShipGuid, IReadOnlyList<(int Good, int Amount)> Goods);

/// <summary>Echter Wohnhaus-Verbrauch einer Ware auf einer Insel (AreaResidenceConsumptionManager): t/min und je
/// Bevölkerungsstufe, ob die Verteilung pausiert ist bzw. gerade beliefert wird.</summary>
public sealed record ResidenceConsumption(int Product, double PerMin, IReadOnlyList<int> PausedTiers, IReadOnlyList<int> ProvidedTiers);

public sealed record SaveTradeData(string File, DateTime Written, long GameTimeMs, IReadOnlyList<TradeRouteInfo> Routes,
    IReadOnlyList<RouteShip> Ships, IReadOnlyList<RouteHistoryEntry> History,
    IReadOnlyDictionary<int, IReadOnlyList<ResidenceConsumption>> Consumption)
{
    /// <summary>Verbrauch je Ware einer Insel (leer, wenn der Spielstand die Insel nicht hat).</summary>
    public IReadOnlyList<ResidenceConsumption> ConsumptionOf(int areaId) =>
        Consumption.TryGetValue(areaId, out var l) ? l : [];

    /// <summary>Abgedeckte Zeitspanne der Historie in Minuten (ältester bis jüngster Eintrag).</summary>
    public double HistoryMinutes => History.Count < 2 ? 0 : (History.Max(h => h.TimeMs) - History.Min(h => h.TimeMs)) / 60000.0;
}

/// <summary>Liest Handelsrouten, Routen-Schiffe und die Lieferhistorie aus einem Spielstand (.a7s, nur lesend).</summary>
public static class SaveTradeReader
{
    public static SaveTradeData Read(string path)
    {
        var fi = new FileInfo(path);
        var data = SaveArchive.ReadInner(path);
        var meta = new FileDb(data);
        var routes = new List<TradeRouteInfo>();
        var sessions = new List<(int Off, int Len)>();
        ReadMeta(meta, routes, sessions);

        var ships = new List<RouteShip>();
        var history = new List<RouteHistoryEntry>();
        var consumption = new Dictionary<int, IReadOnlyList<ResidenceConsumption>>();
        for (var i = 0; i < sessions.Count; i++)
        {
            var (off, len) = sessions[i];
            FileDb sdb;
            try { sdb = new FileDb(data, off, len); }
            catch (InvalidDataException) { continue; }
            ReadSession(sdb, i, ships, history, consumption);
        }
        var now = history.Count > 0 ? history.Max(h => h.TimeMs) : 0;
        return new SaveTradeData(path, fi.LastWriteTime, now, routes, ships, history, consumption);
    }

    private static void ReadMeta(FileDb db, List<TradeRouteInfo> routes, List<(int, int)> sessions)
    {
        var r = db.Reader();
        int id = 0; string name = ""; List<long>? shipIds = null; List<RouteStation>? stations = null;
        int stId = 0, stArea = 0; List<RouteGood>? goods = null;
        int gProd = 0, gAmount = 0, gIndex = 0; bool gLoading = true, inGood = false, inRoute = false, inStation = false;
        while (r.Read())
        {
            switch (r.Kind)
            {
                case FileDbNode.Open:
                    if (r.PathIs("MetaGameManager", "SessionTradeRouteManager", "RouteMap", "#1"))
                    {
                        inRoute = true; id = 0; name = ""; shipIds = []; stations = [];
                    }
                    else if (inRoute && r.Depth == 6 && r.Path[4] == "Stations" && r.Path[5] == "#1")
                    {
                        inStation = true; stId = 0; stArea = 0; goods = [];
                    }
                    else if (inStation && r.Depth == 8 && r.Path[6] == "GoodInfos" && r.Path[7] == "#1")
                    {
                        inGood = true; gProd = 0; gAmount = 0; gIndex = 0; gLoading = true;   // IsLoading fehlt = laden
                    }
                    break;
                case FileDbNode.Attr:
                    if (inGood && r.Depth == 8)
                    {
                        switch (r.Name)
                        {
                            case "ProductGUID": gProd = r.Int32; break;
                            case "Amount": gAmount = r.Int32; break;
                            case "IsLoading": gLoading = r.Int32 != 0; break;
                            case "Index": gIndex = r.Int32; break;
                        }
                    }
                    else if (inStation && r.Depth == 6)
                    {
                        if (r.Name == "StationID") stId = r.Int32;
                        else if (r.Name == "AreaID") stArea = r.Int32;
                    }
                    else if (inRoute && r.Depth == 4)
                    {
                        switch (r.Name)
                        {
                            case "ID": id = r.Int32; break;
                            case "Name": name = r.Utf16; break;
                            case "Ships":
                                for (var o = 0; o + 8 <= r.ValueLength; o += 8) shipIds!.Add(BitConverter.ToInt64(r.Data, r.ValueOffset + o));
                                break;
                        }
                    }
                    else if (r.Name == "BinaryData" && r.PathIs("MetaGameManager", "GameSessions", "#1", "SessionData"))
                        sessions.Add((r.ValueOffset, r.ValueLength));
                    break;
                case FileDbNode.Close:
                    if (inGood && r.Depth == 8) { inGood = false; if (gProd != 0) goods!.Add(new RouteGood(gProd, gAmount, gLoading, gIndex)); }
                    else if (inStation && r.Depth == 6) { inStation = false; stations!.Add(new RouteStation(stId, stArea, goods!)); }
                    else if (inRoute && r.Depth == 4) { inRoute = false; routes.Add(new TradeRouteInfo(id, name, shipIds!, stations!)); }
                    break;
            }
        }
    }

    private static void ReadSession(FileDb db, int sessionIndex, List<RouteShip> ships, List<RouteHistoryEntry> history,
        Dictionary<int, IReadOnlyList<ResidenceConsumption>> consumption)
    {
        var r = db.Reader();
        // Verbrauch: AreaManagers/AreaManager_<AreaID>/AreaResidenceConsumptionManager/ProductDistributionMap/<Ware>/#1
        //   ProductConsumption (t/s), DistributionPausedInfo/<Stufe>/#1: DistributionPaused | CurrentlyProvided
        int cProduct = 0, cTier = 0; double cPerSec = 0; bool inCons = false;
        List<int> cPaused = [], cProvided = [];
        List<ResidenceConsumption>? areaCons = null;
        // Schiffe
        bool inObj = false, isVehicle = false;
        int objGuid = 0, routeId = 0; long metaId = 0; string? shipName = null; float speed = 1;
        List<int> stacks = [], cargo = [];
        // Historie
        int pendingAreaKey = 0, areaId = 0;
        bool inEntry = false;
        int eRoute = 0, eShip = 0, gGood = 0; long eTime = 0; string? eName = null;
        List<(int, int)> eGoods = [];
        while (r.Read())
        {
            switch (r.Kind)
            {
                case FileDbNode.Open:
                    if (r.Depth == 7 && r.Path[1] == "AreaManagers" && r.Path[5] == "objects" && r.Path[6] == "#1")
                    {
                        inObj = true; isVehicle = false; objGuid = 0; routeId = 0; metaId = 0; shipName = null; speed = 1;
                        stacks = []; cargo = [];
                    }
                    else if (inObj && r.Depth == 8 && r.Name == "PropertyTradeRouteVehicle") isVehicle = true;
                    else if (inObj && r.Depth == 11 && r.Path[7] == "ItemContainer" && r.Path[8] == "SlotContainer" && r.Path[9] == "SlotList")
                    {
                        stacks.Add(0); cargo.Add(0);
                    }
                    else if (r.Depth == 3 && r.Path[0] == "GameSessionManager" && r.Path[1] == "AreaInfo") areaId = pendingAreaKey;
                    else if (r.Depth == 4 && r.Name == "AreaResidenceConsumptionManager" && r.Path[1] == "AreaManagers"
                             && r.Path[2].StartsWith("AreaManager_", StringComparison.Ordinal)
                             && int.TryParse(r.Path[2].AsSpan(12), out var consArea))
                        consumption[consArea] = areaCons = [];
                    else if (areaCons is not null && r.Depth == 6 && r.Path[3] == "AreaResidenceConsumptionManager" && r.Path[4] == "ProductDistributionMap")
                    {
                        inCons = true; cPerSec = 0; cPaused = []; cProvided = [];
                    }
                    else if (r.Depth == 8 && r.Path[1] == "AreaInfo" && r.Path[5] == "TradeRouteEntries" && r.Path[4] == "History")
                    {
                        inEntry = true; eRoute = 0; eShip = 0; eTime = 0; eName = null; eGoods = [];
                    }
                    break;
                case FileDbNode.Attr:
                    if (inObj)
                    {
                        if (r.Depth == 7)
                        {
                            if (r.Name == "guid") objGuid = r.Int32;
                        }
                        else if (r.Depth == 8)
                        {
                            switch (r.Path[7])
                            {
                                case "MetaPersistent" when r.Name == "MetaID": metaId = r.Int64; break;
                                case "Nameable" when r.Name == "VehicleName": shipName = r.Utf16; break;
                                case "PropertyTradeRouteVehicle" when r.Name == "TradeRouteID": routeId = r.Int32; break;
                                case "Walking" when r.Name == "ExternalSpeedFactor": speed = r.Single; break;
                            }
                        }
                        else if (r.Depth == 11 && r.Name == "ProductStackSize" && r.Path[9] == "SlotList" && stacks.Count > 0)
                            stacks[^1] = r.Int32;   // Menge im Slot
                        else if (r.Depth == 13 && r.Name == "GUID" && r.Path[9] == "SlotList" && r.Path[11] == "Stack" && cargo.Count > 0)
                            cargo[^1] = r.Int32;
                    }
                    else if (r.Name is null && r.Depth == 2 && r.Path[1] == "AreaInfo") pendingAreaKey = r.Int32;
                    else if (areaCons is not null && r.Depth >= 5 && r.Path.Count > 4 && r.Path[3] == "AreaResidenceConsumptionManager")
                    {
                        if (r.Name is null && r.Depth == 5) cProduct = r.Int32;
                        else if (inCons && r.Depth == 6 && r.Name == "ProductConsumption") cPerSec = r.Single;
                        else if (inCons && r.Name is null && r.Depth == 7) cTier = r.Int32;
                        else if (inCons && r.Depth == 8 && r.Int32 != 0)
                        {
                            if (r.Name == "DistributionPaused") cPaused.Add(cTier);
                            else if (r.Name == "CurrentlyProvided") cProvided.Add(cTier);
                        }
                    }
                    else if (inEntry)
                    {
                        if (r.Depth == 8)
                        {
                            switch (r.Name)
                            {
                                case "RouteID": eRoute = r.Int32; break;
                                case "TraderShip": eShip = r.Int32; break;
                                case "ExecutionTime": eTime = r.Int64; break;
                                case "RouteName": eName = r.Utf16; break;
                            }
                        }
                        else if (r.Depth == 10 && r.Path[8] == "TradedGoods")
                        {
                            if (r.Name == "GoodGuid") gGood = r.Int32;
                            else if (r.Name == "GoodAmount" && gGood != 0) eGoods.Add((gGood, r.Int32));
                        }
                    }
                    break;
                case FileDbNode.Close:
                    if (inCons && r.Depth == 6)
                    {
                        inCons = false;
                        areaCons!.Add(new ResidenceConsumption(cProduct, cPerSec * 60, cPaused, cProvided));
                    }
                    else if (areaCons is not null && r.Depth == 4 && r.Name == "AreaResidenceConsumptionManager") areaCons = null;
                    else if (inObj && r.Depth == 7)
                    {
                        inObj = false;
                        if (isVehicle && metaId != 0)
                            ships.Add(new RouteShip(metaId, objGuid, shipName, routeId,
                                cargo.Zip(stacks, (g, a) => g == 0 ? (0, 0) : (g, a)).ToList(), speed, sessionIndex));
                    }
                    else if (inEntry && r.Depth == 10 && r.Path[8] == "TradedGoods") gGood = 0;
                    else if (inEntry && r.Depth == 8)
                    {
                        inEntry = false;
                        history.Add(new RouteHistoryEntry(areaId, eRoute, eName, eTime, eShip, eGoods));
                    }
                    break;
            }
        }
    }
}

/// <summary>Liest den neuesten Spielstand (alle Profile) einmal je Datei/Änderungszeit und hält das Ergebnis vor.</summary>
public sealed class SaveTradeService(AnnoPaths paths, ActivityLog log)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SaveTradeData? _cache;

    /// <summary>Neuester Spielstand (Pfad, Zeit) oder null.</summary>
    public FileInfo? NewestSave()
    {
        if (!Directory.Exists(paths.AccountsDir)) return null;
        return Directory.EnumerateFiles(paths.AccountsDir, "*.a7s", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).Equals("accountdata.a7s", StringComparison.OrdinalIgnoreCase))
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();
    }

    public async Task<SaveTradeData> GetAsync(string? file, CancellationToken ct)
    {
        var fi = file is null ? NewestSave() : new FileInfo(file);
        if (fi is null || !fi.Exists) throw new InvalidOperationException("Kein Spielstand gefunden.");
        await _gate.WaitAsync(ct);
        try
        {
            if (_cache is not null && _cache.File == fi.FullName && _cache.Written == fi.LastWriteTime) return _cache;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var data = await Task.Run(() => SaveTradeReader.Read(fi.FullName), ct);
            log.Add("Spielstand", $"{fi.Name}: {data.Routes.Count} Routen, {data.Ships.Count} Routen-Schiffe, {data.History.Count} Lieferungen, "
                + $"Verbrauch für {data.Consumption.Count} Inseln ({sw.ElapsedMilliseconds} ms)");
            _cache = data;
            GC.Collect(2, GCCollectionMode.Optimized, false);   // den großen Spielstand-Puffer zügig freigeben
            return data;
        }
        finally { _gate.Release(); }
    }
}
