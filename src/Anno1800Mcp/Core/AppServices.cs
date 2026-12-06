namespace Anno1800Mcp.Core;

/// <summary>Gemeinsame Dienste für GUI und MCP-Server (eine Instanz pro Prozess).</summary>
public sealed class AppServices
{
    public AnnoPaths Paths { get; }
    public ActivityLog Log { get; } = new();
    public ModInventory Mods { get; }
    public ModSnapshots Snapshots { get; }
    public BridgeClient Bridge { get; }
    public BridgeModInstaller BridgeMod { get; }
    public GameMonitor Game { get; }
    public GameData GameData { get; } = new();
    public LuaLibrary Lua { get; }
    public IslandNames IslandNames { get; } = new();
    public HookClient Hook { get; } = new();
    public WorldService World { get; }
    public IslandDirectory Islands { get; }
    public EconomyCache Economy { get; } = new();
    public Core.Graphs.GraphStore Graphs { get; } = new();
    public GameAssets Assets { get; }
    public BuildService Build { get; }
    public ProductionRates Rates { get; }
    public DocklandsReader Docklands { get; }
    public Savegame.SaveTradeService SaveTrade { get; }
    public Savegame.LiveRouteReader LiveRoutes { get; }

    /// <summary>Routen-Daten: live aus dem Spielspeicher (DLL + ReadProcessMemory), sonst aus dem neuesten Autosave.</summary>
    public async Task<Savegame.SaveTradeData> RouteDataAsync(CancellationToken ct)
    {
        try { return await LiveRoutes.ReadAsync(ct); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            Log.Add("Routen", "live nicht lesbar (" + ex.Message + ") → Autosave");
            return await SaveTrade.GetAsync(null, ct);
        }
    }

    /// <summary>PNG-Export eines Graphen (doc, Pfad, Breite, Höhe) – von der GUI gesetzt, null ohne Fenster.</summary>
    public Func<Graphs.GraphDoc, string, int, int, Task>? GraphRenderer { get; set; }

    /// <summary>MCP → GUI: Reiter anzeigen (Name), optional einen Graphen auswählen; Fenster nach vorn holen.</summary>
    public event Action<string, string?>? ShowRequested;
    public void RequestShow(string tab, string? graph = null) => ShowRequested?.Invoke(tab, graph);

    public AppServices()
    {
        Paths = AnnoPaths.Detect();
        Mods = new ModInventory(Paths);
        Snapshots = new ModSnapshots(Paths);
        Bridge = new BridgeClient(Paths);
        BridgeMod = new BridgeModInstaller(Paths);
        Game = new GameMonitor(Paths, Bridge);
        Lua = new LuaLibrary(Bridge, Log);
        World = new WorldService(Paths, Hook, Log);
        Assets = new GameAssets(Paths, Log, GameData);
        Islands = new IslandDirectory(World, Lua, GameData, IslandNames, Log);
        Build = new BuildService(Paths, World, Lua, Islands, GameData, Log);
        Rates = new ProductionRates(World, Lua, Islands, GameData);
        Docklands = new DocklandsReader(Hook, Paths, Log);
        SaveTrade = new Savegame.SaveTradeService(Paths, Log);
        LiveRoutes = new Savegame.LiveRouteReader(Hook, Paths, Log);
        try { Bridge.EnsureDir(); Bridge.ClearStale(); } catch { /* Dokumente nicht beschreibbar → Bridge bleibt aus */ }
    }

    /// <summary>Mod-Inventar für "live" oder einen Snapshot-Namen (z. B. "2025-05-25_225136").</summary>
    public ModInventory ModsFor(string? source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Equals("live", StringComparison.OrdinalIgnoreCase)) return Mods;
        var snap = Snapshots.Find(source) ?? throw new ArgumentException(
            $"Snapshot '{source}' nicht gefunden. Vorhanden: {string.Join(", ", Snapshots.List().Select(s => s.Name))}");
        return new ModInventory(Paths, snap.StateFile, snap.LogFile);
    }
}
