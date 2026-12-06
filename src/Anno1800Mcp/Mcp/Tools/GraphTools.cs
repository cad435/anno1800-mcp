using System.ComponentModel;
using System.Globalization;
using System.Text;
using Anno1800Mcp.Core;
using Anno1800Mcp.Core.Graphs;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

public sealed record GraphNodeInput(
    [property: Description("Eindeutige ID im Graphen (frei wählbar, z. B. 'farm_saint_sere').")] string Id,
    [property: Description("Anzeigename. Leer + guid = Name aus den Spieldaten.")] string? Label = null,
    [property: Description("Zahlenwert des Knotens (Bestand, Anzahl, Produktion …).")] double? Value = null,
    [property: Description("Einheit des Werts (t, t/min, Stk …).")] string? Unit = null,
    [property: Description("Spiel-GUID (Ware, Gebäude, Stufe …) für Name und Icon.")] int? Guid = null,
    [property: Description("Bild als Pfad zu einer PNG-Datei (sonst Icon zur GUID).")] string? Icon = null,
    [property: Description("Zug in der Darstellung: left (Quelle/Farm), right (Verbraucher), up, down.")] string? Direction = null,
    [property: Description("AreaID der Insel, auf die sich der Knoten bezieht.")] int? AreaId = null,
    [property: Description("Objekt-ID (OID) eines Spielobjekts.")] ulong? Oid = null,
    [property: Description("Freie Notiz.")] string? Note = null);

public sealed record GraphEdgeInput(
    [property: Description("ID des Startknotens (Abgang).")] string From,
    [property: Description("ID des Zielknotens (Zugang).")] string To,
    [property: Description("Menge/Fluss (z. B. t/min).")] double? Value = null,
    [property: Description("Höchstwert, z. B. Produktion bei voller Auslastung; Anzeige „Wert (max. Höchstwert)“.")] double? Max = null,
    [property: Description("Einheit.")] string? Unit = null,
    [property: Description("Bezeichnung (z. B. Route oder Ware). Unterscheidet mehrere Verbindungen zwischen denselben Knoten.")] string? Label = null,
    [property: Description("flow (Standard: Warenfluss, zählt in die Bilanz), effect (Wirkung, z. B. Spezialist/Handelskammer → +Produktivität; gestrichelt) oder recipe (Rezept aus den Spieldaten, Werte je Gebäude). effect und recipe zählen nicht in die Bilanz.")] string? Kind = null);

/// <summary>
/// Arbeitsgraph für Agent und Nutzer: Knoten (mit Zahl) und gerichtete Verbindungen (Zugang/Abgang).
/// Der Agent baut ihn Schritt für Schritt auf; die App zeigt ihn live im Tab "Graph" (Federmodell).
/// </summary>
[McpServerToolType]
public sealed class GraphTools(AppServices services)
{
    [McpServerTool(Name = "graph_update")]
    [Description("Baut einen Arbeitsgraphen auf (legt ihn bei Bedarf an): Knoten und gerichtete Verbindungen anlegen/ändern "
        + "(gleiche ID bzw. gleiches From/To/Label = ändern, nur angegebene Felder), Knoten/Verbindungen entfernen. "
        + "Viele Änderungen in EINEM Aufruf. Verbindungen zu unbekannten Knoten legen diese automatisch an. "
        + "Der Nutzer sieht den Graphen live in der App (Tab 'Graph'). Idee: sich durch das Spiel hangeln und Zusammenhänge "
        + "festhalten (z. B. Farmen → Lager → Route → Fabrik), dann mit graph_view lesen.")]
    public string GraphUpdate(
        [Description("Name des Graphen (z. B. 'Kautschuk').")] string graph,
        [Description("Knoten anlegen/ändern.")] GraphNodeInput[]? nodes = null,
        [Description("Verbindungen anlegen/ändern (From → To).")] GraphEdgeInput[]? edges = null,
        [Description("IDs zu entfernender Knoten (samt ihrer Verbindungen).")] string[]? removeNodes = null,
        [Description("Zu entfernende Verbindungen (From/To/Label).")] GraphEdgeInput[]? removeEdges = null,
        [Description("Graph vorher komplett leeren.")] bool clear = false,
        [Description("Kurzbeschreibung des Graphen (Frage, die er beantworten soll).")] string? description = null)
    {
        services.Log.Add("MCP", $"graph_update {graph}: +{nodes?.Length ?? 0} Knoten, +{edges?.Length ?? 0} Verbindungen");
        var autoNodes = new List<string>();
        var doc = services.Graphs.Update(graph, d =>
        {
            if (clear) { d.Nodes.Clear(); d.Edges.Clear(); }
            if (description is not null) d.Description = description;
            foreach (var n in nodes ?? [])
            {
                var node = d.Nodes.FirstOrDefault(x => x.Id == n.Id);
                if (node is null) d.Nodes.Add(node = new GraphNode { Id = n.Id });
                if (n.Label is not null) node.Label = n.Label;
                if (n.Value is not null) node.Value = n.Value;
                if (n.Unit is not null) node.Unit = n.Unit;
                if (n.Guid is not null) node.Guid = n.Guid;
                if (n.Icon is not null) node.Icon = n.Icon;
                if (n.Direction is not null) node.Direction = n.Direction.ToLowerInvariant();
                if (n.AreaId is not null) node.AreaId = n.AreaId;
                if (n.Oid is not null) node.Oid = n.Oid;
                if (n.Note is not null) node.Note = n.Note;
                if (node.Label is null && node.Guid is { } g) node.Label = services.GameData.Name(g);
            }
            foreach (var e in edges ?? [])
            {
                foreach (var id in new[] { e.From, e.To })
                    if (d.Nodes.All(x => x.Id != id)) { d.Nodes.Add(new GraphNode { Id = id, Label = id }); autoNodes.Add(id); }
                var edge = d.Edges.FirstOrDefault(x => x.From == e.From && x.To == e.To && x.Label == e.Label);
                if (edge is null) d.Edges.Add(edge = new GraphEdge { From = e.From, To = e.To, Label = e.Label });
                if (e.Value is not null) edge.Value = e.Value;
                if (e.Max is not null) edge.Max = e.Max;
                if (e.Unit is not null) edge.Unit = e.Unit;
                if (e.Kind is not null) edge.Kind = e.Kind.Equals("flow", StringComparison.OrdinalIgnoreCase) ? null : e.Kind.ToLowerInvariant();
            }
            foreach (var id in removeNodes ?? [])
            {
                d.Nodes.RemoveAll(x => x.Id == id);
                d.Edges.RemoveAll(x => x.From == id || x.To == id);
            }
            foreach (var e in removeEdges ?? [])
                d.Edges.RemoveAll(x => x.From == e.From && x.To == e.To && (e.Label is null || x.Label == e.Label));
        });
        return ToolJson.Serialize(new
        {
            ok = true,
            graph = doc.Name,
            nodes = doc.Nodes.Count,
            edges = doc.Edges.Count,
            autoCreatedNodes = autoNodes.Count > 0 ? autoNodes : null,
            file = services.Graphs.PathOf(doc.Name),
        });
    }

    [McpServerTool(Name = "graph_view", ReadOnly = true)]
    [Description("Liest einen Arbeitsgraphen: je Knoten Wert, Zugänge, Abgänge und Bilanz (Zugänge − Abgänge), dazu Quellen "
        + "(nur Abgänge) und Senken (nur Zugänge). format=text (kompakt) oder json.")]
    public string GraphView(
        [Description("Name des Graphen.")] string graph,
        [Description("text oder json")] string format = "text")
    {
        services.Log.Add("MCP", $"graph_view {graph}");
        var doc = services.Graphs.Get(graph);
        if (doc is null)
            return ToolJson.Serialize(new { ok = false, error = $"Graph '{graph}' gibt es nicht. Vorhanden: {string.Join(", ", services.Graphs.List().Select(g => g.Name))}" });
        if (format.Equals("json", StringComparison.OrdinalIgnoreCase)) return ToolJson.Serialize(doc);

        var balance = GraphStore.Balance(doc);
        var byId = doc.Nodes.ToDictionary(n => n.Id);
        string Name(string id) => byId.TryGetValue(id, out var n) ? $"{n.Label ?? id} [{id}]" : $"[{id}]";
        static string Num(double v) => v.ToString("0.###", CultureInfo.GetCultureInfo("de-DE"));
        string Val(double? v, string? unit) => v is null ? "" : $" {Num(v.Value)}{(unit is null ? "" : " " + unit)}";
        // Fluss: "Wolle: Verbrauch 1,54 t/min (max. 2)"
        string FlowText(GraphEdge e, string other) =>
            $"{Name(other)}:{(e.Label is null ? "" : " " + e.Label)}{Val(e.Value, e.Unit)}{(e.Max is { } m ? $" (max. {Num(m)})" : "")}";

        var sb = new StringBuilder();
        sb.AppendLine($"Graph \"{doc.Name}\" – {doc.Nodes.Count} Knoten, {doc.Edges.Count} Verbindungen (geändert {doc.Updated:dd.MM. HH:mm})");
        if (doc.Description is not null) sb.AppendLine("Frage: " + doc.Description);
        foreach (var n in doc.Nodes)
        {
            var b = balance[n.Id];
            sb.Append($"• {Name(n.Id)}{(n.Value is null ? "" : " =" + Val(n.Value, n.Unit))}");
            if (n.Direction is not null) sb.Append($" ({n.Direction})");
            sb.AppendLine();
            var ins = doc.Edges.Where(e => e.To == n.Id && e.IsFlow).Select(e => FlowText(e, e.From));
            var recipeIn = doc.Edges.Where(e => e.To == n.Id && e.IsRecipe).Select(e => $"{Name(e.From)}{Val(e.Value, e.Unit)}").ToList();
            var recipeOut = doc.Edges.Where(e => e.From == n.Id && e.IsRecipe).Select(e => $"{Name(e.To)}{Val(e.Value, e.Unit)}{(e.Label is null ? "" : " «" + e.Label + "»")}").ToList();
            var effectsIn = doc.Edges.Where(e => e.To == n.Id && !e.IsFlow && !e.IsRecipe).Select(e => $"{Name(e.From)}{(e.Label is null ? "" : " «" + e.Label + "»")}{Val(e.Value, e.Unit)}").ToList();
            var effectsOut = doc.Edges.Where(e => e.From == n.Id && !e.IsFlow && !e.IsRecipe).Select(e => $"{Name(e.To)}{(e.Label is null ? "" : " «" + e.Label + "»")}{Val(e.Value, e.Unit)}").ToList();
            var outs = doc.Edges.Where(e => e.From == n.Id && e.IsFlow).Select(e => FlowText(e, e.To));
            if (b.InCount > 0) sb.AppendLine("    zu ← " + string.Join("; ", ins));
            if (b.OutCount > 0) sb.AppendLine("    ab → " + string.Join("; ", outs));
            if (b.InCount > 0 || b.OutCount > 0) sb.AppendLine($"    Bilanz {Num(b.In - b.Out)} (zu {Num(b.In)}, ab {Num(b.Out)})");
            if (recipeIn.Count > 0) sb.AppendLine("    Rezept ← " + string.Join("; ", recipeIn));
            if (recipeOut.Count > 0) sb.AppendLine("    Rezept → " + string.Join("; ", recipeOut));
            if (effectsIn.Count > 0) sb.AppendLine("    beeinflusst von ⇠ " + string.Join("; ", effectsIn));
            if (effectsOut.Count > 0) sb.AppendLine("    wirkt auf ⇢ " + string.Join("; ", effectsOut));
            if (n.Note is not null) sb.AppendLine("    Notiz: " + n.Note);
        }
        var sources = doc.Nodes.Where(n => balance[n.Id].InCount == 0 && balance[n.Id].OutCount > 0).Select(n => n.Label ?? n.Id).ToList();
        var sinks = doc.Nodes.Where(n => balance[n.Id].OutCount == 0 && balance[n.Id].InCount > 0).Select(n => n.Label ?? n.Id).ToList();
        var loose = doc.Nodes.Where(n => doc.Edges.All(e => e.From != n.Id && e.To != n.Id)).Select(n => n.Label ?? n.Id).ToList();
        if (sources.Count > 0) sb.AppendLine("Quellen: " + string.Join(", ", sources));
        if (sinks.Count > 0) sb.AppendLine("Senken: " + string.Join(", ", sinks));
        if (loose.Count > 0) sb.AppendLine("Ohne Verbindung: " + string.Join(", ", loose));
        return sb.ToString();
    }

    [McpServerTool(Name = "graph_list", ReadOnly = true)]
    [Description("Listet die gespeicherten Arbeitsgraphen (Name, Knoten, Verbindungen, zuletzt geändert).")]
    public string GraphList() => ToolJson.Serialize(services.Graphs.List().Select(g => new
    {
        name = g.Name, description = g.Description, nodes = g.Nodes.Count, edges = g.Edges.Count, updated = g.Updated,
    }));

    [McpServerTool(Name = "app_show")]
    [Description("Schaltet die App (Fenster 'Anno 1800 MCP') auf einen Reiter um und holt sie nach vorn – z. B. tab='Graph' "
        + "mit graph='Kautschuk', damit der Nutzer den Graphen sieht. Reiter: Status, Mods, Lua, Graph, Protokoll.")]
    public string AppShow(
        [Description("Reiter: Status, Mods, Lua, Graph, Protokoll.")] string tab = "Graph",
        [Description("Nur beim Reiter Graph: diesen Graphen auswählen.")] string? graph = null)
    {
        services.Log.Add("MCP", $"app_show {tab} {graph}");
        if (!ViewModels.MainWindowViewModel.Tabs.Contains(tab, StringComparer.OrdinalIgnoreCase))
            return ToolJson.Serialize(new { ok = false, error = "Reiter unbekannt: " + string.Join(", ", ViewModels.MainWindowViewModel.Tabs) });
        if (graph is not null && services.Graphs.Get(graph) is null)
            return ToolJson.Serialize(new { ok = false, error = $"Graph '{graph}' gibt es nicht." });
        services.RequestShow(tab, graph);
        return ToolJson.Serialize(new { ok = true, tab, graph });
    }

    [McpServerTool(Name = "graph_delete", Destructive = true)]
    [Description("Löscht einen Arbeitsgraphen.")]
    public string GraphDelete([Description("Name des Graphen.")] string graph) =>
        ToolJson.Serialize(new { ok = services.Graphs.Delete(graph), graph });

    [McpServerTool(Name = "graph_snapshot", ReadOnly = true)]
    [Description("Rendert einen Arbeitsgraphen als PNG (eingepasst, Anno-Stil, Spiel-Icons) und liefert den Dateipfad – "
        + "zum Ansehen durch den Agenten oder zum Weitergeben. Braucht die laufende App (GUI).")]
    public async Task<string> GraphSnapshot(
        [Description("Name des Graphen.")] string graph,
        [Description("Breite in Pixel.")] int width = 1600,
        [Description("Höhe in Pixel.")] int height = 1000)
    {
        services.Log.Add("MCP", $"graph_snapshot {graph}");
        var doc = services.Graphs.Get(graph);
        if (doc is null) return ToolJson.Serialize(new { ok = false, error = $"Graph '{graph}' gibt es nicht." });
        if (services.GraphRenderer is not { } render) return ToolJson.Serialize(new { ok = false, error = "GUI noch nicht bereit." });
        var path = Path.ChangeExtension(services.Graphs.PathOf(graph), ".png");
        await render(doc, path, Math.Clamp(width, 300, 6000), Math.Clamp(height, 200, 6000));
        return ToolJson.Serialize(new { ok = true, graph, png = path });
    }

    [McpServerTool(Name = "graph_expand")]
    [Description("Hängt aus den SPIELDATEN (nicht live) die Produktionskette an einen Graphen an: für eine Ware ihre "
        + "Erzeuger (links) und Verbraucher (rechts: Fabriken und Bevölkerungsstufen mit Bedarf), für ein Gebäude seine "
        + "Eingangs- und Ausgangswaren. depth > 1 folgt der Kette weiter (Eingänge der Erzeuger bzw. Produkte der Verbraucher). "
        + "Knoten-IDs sind 'g<GUID>', so verschmelzen mehrere Aufrufe. Verbindungen sind Art 'recipe' (Menge je Minute für EIN "
        + "Gebäude, nicht in der Bilanz). Live-Zahlen (Gebäudeanzahl, tatsächliche Flüsse) danach per graph_update als flow ergänzen.")]
    public string GraphExpand(
        [Description("Name des Graphen (wird bei Bedarf angelegt).")] string graph,
        [Description("GUID der Ware oder des Produktionsgebäudes (z. B. 1010255 = Kautschuk).")] int guid,
        [Description("producers (woher), consumers (wohin) oder both.")] string direction = "both",
        [Description("Tiefe der Kette (1–4).")] int depth = 1,
        [Description("Bevölkerungsstufen mit Bedarf als Verbraucher anhängen.")] bool population = true,
        [Description("Höchstzahl neuer Knoten (Schutz vor riesigen Graphen).")] int maxNodes = 60,
        [Description("Items/Spezialisten anhängen, die auf die Gebäude wirken (Produktivität, Fruchtbarkeit, Zusatzprodukt …), als effect-Verbindungen.")] bool items = false,
        [Description("Höchstzahl Items je Gebäude (direkt adressierte und Produktivitäts-Items zuerst).")] int itemsPerBuilding = 8)
    {
        services.Log.Add("MCP", $"graph_expand {graph} {guid} {direction} depth={depth}");
        var data = services.GameData;
        if (!data.Loaded) return ToolJson.Serialize(new { ok = false, error = $"Spieldaten fehlen: {data.FilePath}" });
        direction = direction.ToLowerInvariant();
        bool up = direction is "producers" or "both", down = direction is "consumers" or "both";
        depth = Math.Clamp(depth, 1, 4);
        var added = new List<string>();
        var truncated = false;
        var buildings = new HashSet<int>();
        var itemCount = 0;

        var doc = services.Graphs.Update(graph, d =>
        {
            string Id(int g) => "g" + g;
            bool Node(int g, string? dir)
            {
                var id = Id(g);
                if (d.Nodes.Any(n => n.Id == id)) return true;
                if (added.Count >= maxNodes) { truncated = true; return false; }
                d.Nodes.Add(new GraphNode { Id = id, Guid = g, Label = data.Name(g), Direction = dir });
                added.Add(id);
                return true;
            }
            void Edge(int from, int to, double amount, double? cycle, string? label = null)
            {
                string f = Id(from), t = Id(to);
                if (d.Edges.Any(e => e.From == f && e.To == t)) return;
                d.Edges.Add(new GraphEdge
                {
                    From = f, To = t, Label = label, Kind = "recipe",
                    Value = cycle is > 0 ? Math.Round(amount / cycle.Value * 60, 3) : null,
                    Unit = cycle is > 0 ? "t/min je Gebäude" : null,
                });
            }

            var isBuilding = data.Factory(guid) is not null;
            Node(guid, null);
            // Breitensuche: (GUID, ist Gebäude, Seite, Tiefe)
            var queue = new Queue<(int Guid, bool Building, bool Up, int Depth)>();
            if (up) queue.Enqueue((guid, isBuilding, true, 0));
            if (down) queue.Enqueue((guid, isBuilding, false, 0));
            var seen = new HashSet<(int, bool)>();
            while (queue.Count > 0)
            {
                var (g, building, side, level) = queue.Dequeue();
                if (!seen.Add((g, side)) || level >= depth && !building) continue;
                if (building)
                {
                    buildings.Add(g);
                    // Gebäude: Eingänge (Richtung Quelle) bzw. Ausgänge (Richtung Verbraucher)
                    var f = data.Factory(g)!.Value;
                    foreach (var (p, amount) in side ? f.Inputs : f.Outputs)
                    {
                        if (!Node(p, side ? "left" : "right")) continue;
                        if (side) Edge(p, g, amount, f.Cycle); else Edge(g, p, amount, f.Cycle);
                        if (level < depth) queue.Enqueue((p, false, side, level));
                    }
                }
                else if (side)
                {
                    foreach (var (b, amount, cycle) in data.ProducersOf(g))
                    {
                        if (!Node(b, "left")) continue;
                        Edge(b, g, amount, cycle);
                        queue.Enqueue((b, true, true, level + 1));
                    }
                }
                else
                {
                    foreach (var (b, amount, cycle) in data.ConsumersOf(g))
                    {
                        if (!Node(b, "right")) continue;
                        Edge(g, b, amount, cycle);
                        queue.Enqueue((b, true, false, level + 1));
                    }
                    if (population)
                        foreach (var (lvl, need) in data.PopulationNeeding(g))
                        {
                            if (!Node(lvl, "right")) continue;
                            Edge(g, lvl, 0, null, need.SupplyWeight > 0 ? "Grundbedarf" : "Luxusbedarf");
                        }
                }
            }

            if (items)
                foreach (var b in buildings)
                {
                    var candidates = services.Assets.ItemsAffecting(b)
                        .OrderByDescending(x => x.Direct)
                        .ThenByDescending(x => x.Info.Effects.Any(e => e.Kind is "productivity" or "extraOutput" or "fertility"))
                        .Take(Math.Clamp(itemsPerBuilding, 1, 50));
                    foreach (var (item, direct, info) in candidates)
                    {
                        var id = Id(item);
                        if (d.Nodes.All(n => n.Id != id))
                        {
                            if (added.Count >= maxNodes) { truncated = true; break; }
                            d.Nodes.Add(new GraphNode
                            {
                                Id = id, Guid = item, Label = data.Name(item), Direction = "down",
                                Note = Socket(info.Template) + (direct ? "" : " (wirkt über eine Gebäudegruppe)"),
                            });
                            added.Add(id);
                        }
                        if (d.Edges.Any(e => e.From == id && e.To == Id(b))) continue;
                        d.Edges.Add(new GraphEdge { From = id, To = Id(b), Kind = "effect", Label = EffectText(info.Effects, data) });
                        itemCount++;
                    }
                }
        });
        return ToolJson.Serialize(new
        {
            ok = true,
            graph = doc.Name,
            addedNodes = added.Count,
            totalNodes = doc.Nodes.Count,
            totalEdges = doc.Edges.Count,
            itemEffects = items ? itemCount : (int?)null,
            assetsState = items && !services.Assets.IsReady ? "Spiel-Assets noch nicht geladen: " + services.Assets.State : null,
            truncated = truncated ? $"Abgebrochen bei {maxNodes} neuen Knoten – depth verringern oder maxNodes erhöhen." : null,
        });
    }

    /// <summary>Wo das Item eingesetzt wird (nach Template).</summary>
    private static string Socket(string? template) => template switch
    {
        "GuildhouseItem" => "Handelskammer-Item",
        "TownhallItem" => "Rathaus-Item",
        "HarborOfficeItem" => "Hafenmeisterei-Item",
        "CultureItem" => "Zoo/Museum",
        "VehicleItem" or "ShipSpecialist" => "Schiffs-Item",
        null => "Item",
        _ => template,
    };

    /// <summary>Wirkungen eines Items als kurzer Text, z. B. "+25 % Produktivität; Zusatzprodukt Kautschuk".</summary>
    private static string EffectText(IEnumerable<Core.GameAssets.ItemEffect> effects, GameData data)
    {
        static string N(double v) => v.ToString("+0.##;-0.##", System.Globalization.CultureInfo.GetCultureInfo("de-DE"));
        string Name(int? g) => g is { } x ? data.Name(x) : "?";
        var parts = effects.Select(e => e.Kind switch
        {
            "productivity" => $"{N(e.Value ?? 0)}{(e.Percent ? " %" : "")} Produktivität",
            "fertility" => $"Fruchtbarkeit: {Name(e.A)}",
            "extraOutput" => $"Zusatzprodukt {Name(e.A)}" + (e.Value is { } c and > 0 ? $" (jeder {c:0}. Zyklus)" : ""),
            "replaceInput" => $"{Name(e.A)} → {Name(e.B)}",
            "inputAmount" => $"{Name(e.A)} {N(e.Value ?? 0)}",
            "area" => $"Feldbedarf {N(e.Value ?? 0)} %",
            "workforce" => $"Arbeitskraft {N(e.Value ?? 0)}{(e.Percent ? " %" : "")}",
            "maintenance" => $"Unterhalt {N(e.Value ?? 0)}{(e.Percent ? " %" : "")}",
            "replaceWorkforce" => $"Arbeitskraft: {Name(e.A)}",
            _ => e.Kind,
        }).Distinct().ToList();
        return parts.Count == 0 ? "Wirkung" : string.Join("; ", parts.Take(3)) + (parts.Count > 3 ? " …" : "");
    }
}
