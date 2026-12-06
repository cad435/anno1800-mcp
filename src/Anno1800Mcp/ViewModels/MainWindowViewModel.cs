using System.Collections.ObjectModel;
using Anno1800Mcp.Core;
using Anno1800Mcp.Core.Graphs;
using Anno1800Mcp.Mcp;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Anno1800Mcp.ViewModels;

public sealed record ModRow(string Name, string Version, string SubMods, string Status, bool Installed, string? Url);

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly McpHost _host;
    private readonly DispatcherTimer _timer;

    public MainWindowViewModel(AppServices services, McpHost host)
    {
        _services = services;
        _host = host;
        foreach (var e in services.Log.Snapshot()) LogLines.Add(e.ToString());
        services.Log.EntryAdded += e => Dispatcher.UIThread.Post(() =>
        {
            LogLines.Insert(0, e.ToString());
            if (LogLines.Count > 500) LogLines.RemoveAt(LogLines.Count - 1);
        });
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Poll());
        services.Graphs.Changed += name => Dispatcher.UIThread.Post(() => OnGraphChanged(name));
        services.Assets.Updated += () => Dispatcher.UIThread.Post(() => { LoadGraph(); AssetsUpdated?.Invoke(); });  // Icons/Texturen verfügbar
        services.ShowRequested += (tab, graph) => Dispatcher.UIThread.Post(() => Show(tab, graph));
        RefreshGraphNames();
        SelectedGraph = GraphNames.FirstOrDefault();
    }

    // ---------------------------------------------------------------- Reiter (auch per MCP app_show)
    public static readonly string[] Tabs = ["Status", "Mods", "Lua", "Graph", "Protokoll"];
    [ObservableProperty] private int _selectedTabIndex;

    /// <summary>Fenster nach vorn holen (MainWindow hört darauf).</summary>
    public event Action? BringToFrontRequested;

    private void Show(string tab, string? graph)
    {
        var i = Array.FindIndex(Tabs, t => t.Equals(tab, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) SelectedTabIndex = i;
        if (graph is not null)
        {
            RefreshGraphNames();
            var match = GraphNames.FirstOrDefault(n => n.Equals(graph, StringComparison.OrdinalIgnoreCase));
            if (match is not null) SelectedGraph = match;
        }
        BringToFrontRequested?.Invoke();
    }

    // ---------------------------------------------------------------- Graph-Tab
    public ObservableCollection<string> GraphNames { get; } = [];
    [ObservableProperty] private string? _selectedGraph;
    [ObservableProperty] private GraphDoc? _currentGraph;
    [ObservableProperty] private bool _followLatestGraph = true;
    [ObservableProperty] private string _graphInfo = "";

    partial void OnSelectedGraphChanged(string? value) => LoadGraph();

    private void OnGraphChanged(string name)
    {
        RefreshGraphNames();
        if (FollowLatestGraph && SelectedGraph != name && GraphNames.Contains(name)) SelectedGraph = name;
        else if (SelectedGraph == name || SelectedGraph is null) LoadGraph();
    }

    private void RefreshGraphNames()
    {
        var names = _services.Graphs.List().Select(g => g.Name).ToList();
        foreach (var gone in GraphNames.Where(n => !names.Contains(n)).ToList()) GraphNames.Remove(gone);
        foreach (var n in names.Where(n => !GraphNames.Contains(n))) GraphNames.Add(n);
    }

    private void LoadGraph()
    {
        CurrentGraph = SelectedGraph is null ? null : _services.Graphs.Get(SelectedGraph);
        GraphInfo = CurrentGraph is null ? "" : $"{CurrentGraph.Nodes.Count} Knoten, {CurrentGraph.Edges.Count} Verbindungen, geändert {CurrentGraph.Updated:HH:mm:ss}";
    }

    /// <summary>Spiel-Assets (Icons, Texturen) sind bereit – Fenster lädt dann die Pergament-Textur.</summary>
    public event Action? AssetsUpdated;

    public string? UiTexturePath(string name) => _services.Assets.UiTexture(name);

    /// <summary>Ordner der entpackten Oberflächen-Texturen (für den Anno-Stil).</summary>
    public string UiDir => _services.Assets.UiDir;

    /// <summary>Das Fenster liefert hier den PNG-Export (MCP-Tool graph_snapshot).</summary>
    public void SetGraphRenderer(Func<GraphDoc, string, int, int, Task> renderer) => _services.GraphRenderer = renderer;

    /// <summary>Bild eines Knotens: Datei aus Icon, sonst Spiel-Icon zur GUID (sobald entpackt).</summary>
    public string? IconPathFor(GraphNode node)
    {
        if (node.Icon is { } path && File.Exists(path)) return path;
        return node.Guid is { } g ? _services.Assets.IconPng(g) : null;
    }

    public string McpUrl => _host.Url;
    public string ClaudeAddCommand => _host.ClaudeAddCommand;
    public string InstallDir => _services.Paths.InstallDir ?? "nicht gefunden (Ubisoft-Registry)";
    public string DocumentsDir => _services.Paths.Documents;

    [ObservableProperty] private string _mcpState = "startet …";
    // Statusanzeigen in der Titelleiste
    [ObservableProperty] private bool _gameOk;
    [ObservableProperty] private string _gameChip = "Spiel aus";
    [ObservableProperty] private bool _bridgeOk;
    [ObservableProperty] private string _bridgeChip = "Lua-Bridge aus";
    [ObservableProperty] private bool _mcpOk;
    [ObservableProperty] private string _mcpChip = "MCP startet";
    [ObservableProperty] private string _assetsState = "–";
    [ObservableProperty] private string _gameState = "–";
    [ObservableProperty] private string _bridgeState = "–";
    [ObservableProperty] private string _newestSave = "–";
    [ObservableProperty] private string _planSummary = "";
    [ObservableProperty] private string? _selectedSource;
    [ObservableProperty] private string _bridgeModState = "–";
    [ObservableProperty] private string _bridgeModButton = "Bridge-Mod installieren";
    [ObservableProperty] private string _luaInput = "return ts.Selection.Object.GUID";
    [ObservableProperty] private string _luaOutput = "";
    /// <summary>Bau-Werkzeuge (MCP build) erlauben – nur für Testspielstände, wird nicht gespeichert.</summary>
    [ObservableProperty] private bool _allowBuild;

    partial void OnAllowBuildChanged(bool value)
    {
        _services.Build.Enabled = value;
        _services.Log.Add("Bauen", value ? "Bau-Werkzeuge erlaubt" : "Bau-Werkzeuge gesperrt");
    }

    [RelayCommand]
    private void InstallBridgeMod()
    {
        try
        {
            _services.BridgeMod.Install();
            _services.Log.Add("Bridge", $"Bridge-Mod installiert nach {_services.BridgeMod.GetState().Target}. Spielstand (neu) laden.");
        }
        catch (Exception ex) { _services.Log.Add("Bridge", "Installation fehlgeschlagen: " + ex.Message); }
        Poll();
    }

    [RelayCommand]
    private async Task RunLuaAsync()
    {
        LuaOutput = "läuft …";
        try
        {
            var r = await _services.Bridge.EvalAsync(LuaInput, TimeSpan.FromSeconds(5));
            LuaOutput = r.Ok
                ? $"OK ({r.Ms} ms im Spiel, {r.RoundTripMs:0} ms gesamt)\n{(r.Result is { } j ? System.Text.Json.JsonSerializer.Serialize(j, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) : "nil")}"
                : $"FEHLER: {r.Error}";
        }
        catch (Exception ex) { LuaOutput = "FEHLER: " + ex.Message; }
    }

    public ObservableCollection<string> Sources { get; } = [];
    public ObservableCollection<ModRow> RequiredMods { get; } = [];
    public ObservableCollection<ModRow> OtherMods { get; } = [];
    public ObservableCollection<string> LogLines { get; } = [];

    public async Task StartAsync()
    {
        try
        {
            await _host.StartAsync();
            McpState = $"läuft auf {McpUrl}";
            McpOk = true;
            McpChip = "MCP bereit";
        }
        catch (Exception ex)
        {
            McpState = "FEHLER: " + ex.Message;
            McpChip = "MCP Fehler";
            _services.Log.Add("MCP", "Start fehlgeschlagen: " + ex);
        }
        _services.Assets.Start();
        Poll();
        RefreshSources();
        _timer.Start();
    }

    partial void OnSelectedSourceChanged(string? value) => LoadPlan();

    [RelayCommand]
    private void Refresh()
    {
        Poll();
        RefreshSources();
    }

    private void RefreshSources()
    {
        var keep = SelectedSource;
        Sources.Clear();
        Sources.Add("live");
        foreach (var s in _services.Snapshots.List()) Sources.Add(s.Name);
        SelectedSource = keep is not null && Sources.Contains(keep) ? keep : Sources.Count > 1 ? Sources[1] : "live";
        LoadPlan();
    }

    private void Poll()
    {
        try
        {
            if (_services.Snapshots.CaptureIfNew() is { } snap)
            {
                _services.Log.Add("Mods", $"Neuer Mod-Loader-Lauf archiviert: {snap.Name}");
                RefreshSources();
            }
        }
        catch (Exception ex) { _services.Log.Add("Mods", "Snapshot fehlgeschlagen: " + ex.Message); }

        var s = _services.Game.GetStatus(1);
        GameState = s.Running
            ? $"läuft (PID {s.ProcessId}{(s.StartedAt is { } t ? $", seit {t:HH:mm}" : "")})"
            : s.ExeFound ? "nicht gestartet" : "Anno1800.exe nicht gefunden";
        BridgeState = s.BridgeState;
        GameOk = s.Running;
        GameChip = s.Running ? "Spiel läuft" : "Spiel aus";
        BridgeOk = s.BridgeConnected;
        BridgeChip = s.BridgeMode == "trigger" ? "Lua-Bridge Notbetrieb"
            : s.BridgeConnected ? "Lua-Bridge verbunden"
            : s.LuaCrash is not null ? "Lua-Engine abgestürzt"
            : "Lua-Bridge aus";
        AssetsState = _services.Assets.State;
        var bm = _services.BridgeMod.GetState();
        BridgeModState = !bm.Installed ? "nicht installiert"
            : bm.UpdateAvailable ? $"installiert v{bm.InstalledVersion}, neue Version v{bm.BundledVersion} verfügbar"
            : $"installiert v{bm.InstalledVersion}";
        BridgeModButton = !bm.Installed ? "Bridge-Mod installieren" : "Bridge-Mod aktualisieren";
        NewestSave = s.NewestSaves.FirstOrDefault() is { } sv ? $"{sv.Profile} / {sv.File}  ({sv.LastWrite:dd.MM.yyyy HH:mm})" : "–";
    }

    private void LoadPlan()
    {
        RequiredMods.Clear();
        OtherMods.Clear();
        try
        {
            var plan = _services.ModsFor(SelectedSource).BuildRestorePlan();
            foreach (var r in plan.Required) RequiredMods.Add(ToRow(r));
            foreach (var r in plan.SubscribedButNotLoaded) OtherMods.Add(ToRow(r));
            PlanSummary = plan.ReferenceRun is null
                ? "Kein Mod-Loader-Lauf in dieser Quelle."
                : $"Lauf vom {plan.ReferenceRun:dd.MM.yyyy HH:mm}: {plan.Required.Count} Mods benötigt, {plan.Missing} fehlen.";
        }
        catch (Exception ex) { PlanSummary = "Fehler: " + ex.Message; }
    }

    private static ModRow ToRow(RestoreItem r) => new(
        r.Name,
        r.Version ?? "",
        r.SubModCount > 0 ? $"{r.SubModCount} Teil-Mods" : "",
        r.Installed ? "installiert" : "FEHLT",
        r.Installed,
        r.Url);
}
