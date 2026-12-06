using System.ComponentModel;
using System.Text;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

public sealed record BuildingInput(
    [property: Description("Gebäude: GUID oder genauer Name (deutsch/englisch/intern), z. B. 1010343 oder 'Bauernhaus'.")] string Building,
    [property: Description("Kleinste x-Tile-Koordinate der Fläche (Zeile in island_map).")] int X,
    [property: Description("Kleinste z-Tile-Koordinate der Fläche (Spalte in island_map).")] int Z,
    [property: Description("Drehung 0, 90, 180 oder 270 Grad. Bei 90/270 sind Breite und Tiefe vertauscht.")] int Rotation = 0);

public sealed record StreetInput(
    [property: Description("Straßentyp: GUID oder Name, Standard 'Feldweg' (1000178); Pflasterstraße = 1010035.")] string? Type = null,
    [property: Description("Start-Tile [x, z]. Mit 'to': gerade Strecke bzw. L-Form (erst entlang x, dann z).")] int[]? From = null,
    [property: Description("End-Tile [x, z].")] int[]? To = null,
    [property: Description("Alternativ: komplette Tile-Liste [[x, z], …], Nachbar-Tiles in x oder z.")] int[][]? Path = null);

/// <summary>Bauen ohne Maus (nur aktive Session, eigener Testspielstand) und Inselkarte zum Planen.</summary>
[McpServerToolType]
public sealed class BuildTools(AppServices services)
{
    private GameData Data => services.GameData;

    [McpServerTool(Name = "island_map", ReadOnly = true)]
    [Description("Textkarte einer Insel aus dem Speicher (Hook-DLL) zum Planen von Bauten: Zeilen = x, Spalten = z (Tile-Koordinaten "
        + "wie bei build). Zeichen: # Feldweg, = Pflasterstraße, Buchstaben = Gebäudeart (Legende), . = keine Straße/kein Gebäude "
        + "(Gelände, Wasser und Küste sind NICHT erkennbar). Dazu die Gebäude im Ausschnitt mit Fläche und Drehung.")]
    public async Task<string> IslandMap(
        [Description("Inselname (Teilstring) oder AreaID, siehe islands_list.")] string island,
        [Description("Ausschnitt [x0, z0, x1, z1] (inklusive). Leer = Siedlung mit Rand 6, höchstens 100×100.")] int[]? region = null,
        [Description("Gebäudeliste mit ausgeben.")] bool listBuildings = true,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"island_map {island}");
        try
        {
            var (islands, _, _) = await services.Islands.GetAsync(false, ct);
            var info = IslandDirectory.Resolve(islands, island);
            var snap = await services.World.GetAsync(TimeSpan.FromSeconds(15), ct);
            var grid = new IslandGrid(snap, Data, info.AreaId);
            var blueprints = await services.Build.BlueprintOidsAsync(info.AreaId, grid.Buildings.Select(f => f.Obj), ct);
            int x0, z0, x1, z1;
            if (region is { Length: 4 }) (x0, z0, x1, z1) = (region[0], region[1], region[2], region[3]);
            else if (grid.SettlementBounds(Data, 6) is { } b) (x0, z0, x1, z1) = b;
            else return ToolJson.Serialize(new { ok = false, error = $"{info.Label}: keine Gebäude mit bekannter Fläche." });
            string? cut = null;
            if (x1 - x0 + 1 > 100 || z1 - z0 + 1 > 100)
            {
                cut = $"Ausschnitt {x0}–{x1} × {z0}–{z1} auf 100×100 gekürzt; mit 'region' gezielt wählen.";
                x1 = Math.Min(x1, x0 + 99); z1 = Math.Min(z1, z0 + 99);
            }

            var legend = new SortedDictionary<char, string>();
            var sb = new StringBuilder();
            sb.Append("      ");
            for (var z = z0; z <= z1; z++) sb.Append(z % 10 == 0 ? '|' : ' ');
            sb.Append('\n').Append("    z ");
            for (var z = z0; z <= z1;)
            {
                if (z % 10 == 0 && z + 4 <= z1 + 1) { sb.Append(z.ToString().PadRight(4)[..4]); z += 4; }
                else { sb.Append(' '); z++; }
            }
            sb.Append('\n');
            for (var x = x0; x <= x1; x++)
            {
                sb.Append(x.ToString().PadLeft(5)).Append(' ');
                for (var z = z0; z <= z1; z++)
                {
                    char c;
                    if (grid.BuildingAt(x, z) is { } fp)
                    {
                        var (ch, text) = IslandExporter.KindOf(Data.Template(fp.Obj.Guid) ?? "?");
                        if (blueprints?.Contains(fp.Obj.Oid) == true) (ch, text) = ('+', "Blaupause (geplant, Baumaterial fehlt)");
                        legend[ch] = text;
                        c = ch;
                    }
                    else
                    {
                        var t = grid.TileAt(x, z);
                        c = t switch { 0 => '.', 0x0A => '#', 0x0B => '=', _ => char.ToLowerInvariant(t.ToString("X")[^1]) };
                        if (t is not (0 or 0x0A or 0x0B)) legend[c] = $"Raster-Code 0x{t:X2} (Bedeutung offen)";
                    }
                    sb.Append(c);
                }
                sb.Append('\n');
            }
            legend['#'] = "Feldweg"; legend['='] = "Pflasterstraße"; legend['.'] = "frei oder unbekannt (Gelände nicht erkennbar)";

            var inRegion = grid.Buildings
                .Where(f => f.X0 + f.W - 1 >= x0 && f.X0 <= x1 && f.Z0 + f.H - 1 >= z0 && f.Z0 <= z1)
                .OrderBy(f => f.X0).ThenBy(f => f.Z0).ToList();
            return ToolJson.Serialize(new
            {
                island = info.Label,
                areaId = info.AreaId,
                region = new[] { x0, z0, x1, z1 },
                note = cut,
                blueprints = blueprints is null ? "nicht lesbar (nur in der aktiven Session)" : $"{blueprints.Count} (Zeichen +)",
                map = sb.ToString(),
                legend = legend.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value),
                buildings = listBuildings
                    ? inRegion.Take(200).Select(f => $"{Data.Name(f.Obj.Guid)} ({f.Obj.Guid}) x {f.X0} z {f.Z0} {f.W}×{f.H} rot {f.RotDeg}"
                        + (blueprints?.Contains(f.Obj.Oid) == true ? " Blaupause" : ""))
                    : null,
                moreBuildings = listBuildings && inRegion.Count > 200 ? inRegion.Count - 200 : (int?)null,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "island_blueprints", ReadOnly = true)]
    [Description("Geplante Gebäude (Blaupausen) einer Insel: gesetzt, aber mangels Baumaterial noch nicht gebaut. Anzahl je "
        + "Gebäudetyp und Lage (Koordinaten wie island_map). Nur in der aktiven Session lesbar.")]
    public async Task<string> IslandBlueprints(
        [Description("Inselname (Teilstring) oder AreaID, siehe islands_list.")] string island,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"island_blueprints {island}");
        try
        {
            var (islands, _, _) = await services.Islands.GetAsync(false, ct);
            var info = IslandDirectory.Resolve(islands, island);
            var snap = await services.World.GetAsync(TimeSpan.FromSeconds(15), ct);
            var grid = new IslandGrid(snap, Data, info.AreaId);
            var bp = await services.Build.BlueprintOidsAsync(info.AreaId, grid.Buildings.Select(f => f.Obj), ct);
            if (bp is null)
                return ToolJson.Serialize(new { ok = false, island = info.Label, error = $"{info.SessionName} ist nicht die aktive Session "
                    + "(oder die Lua-Bridge antwortet nicht). Blaupausen sind nur dort lesbar." });
            var list = grid.Buildings.Where(f => bp.Contains(f.Obj.Oid)).OrderBy(f => f.X0).ThenBy(f => f.Z0).ToList();
            return ToolJson.Serialize(new
            {
                island = info.Label,
                areaId = info.AreaId,
                blueprints = list.Count,
                buildings = grid.Buildings.Count,
                byType = list.GroupBy(f => Data.Name(f.Obj.Guid)).OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count()),
                list = list.Take(300).Select(f => new { building = Data.Name(f.Obj.Guid), guid = f.Obj.Guid, x = f.X0, z = f.Z0, w = f.W, h = f.H, rotation = f.RotDeg, oid = f.Obj.Oid }),
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "build", Destructive = false, Idempotent = false)]
    [Description("Baut im laufenden Spiel ohne Maus: Gebäude (mit Drehung) und Straßen auf einer eigenen Insel der AKTIVEN Session. "
        + "Spielregeln gelten wie bei einem Klick (Kosten, Baugrund, Einflussbereich). Vorher Platzprüfung gegen Gebäude/Straßen aus dem "
        + "Speicher, nachher Kontrolle, was wirklich steht. Viele Gebäude eines Typs gehen in einem Spieltick. Nur wenn in der App "
        + "„Bauen erlauben“ an ist (nur Testspielstände). Koordinaten wie island_map.")]
    public async Task<string> Build(
        [Description("Inselname (Teilstring) oder AreaID.")] string island,
        [Description("Gebäude: {building, x, z, rotation}.")] List<BuildingInput>? buildings = null,
        [Description("Straßen: {type?, from, to} oder {type?, path}.")] List<StreetInput>? streets = null,
        [Description("Nachher aus dem Speicher prüfen, was gebaut wurde (~6 s).")] bool verify = true,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"build {island}: {buildings?.Count ?? 0} Gebäude, {streets?.Count ?? 0} Straßen");
        try
        {
            var bItems = (buildings ?? []).Select(b => new BuildItem(Data.ResolveBuildable(b.Building), b.X, b.Z, b.Rotation)).ToList();
            var sItems = (streets ?? []).Select(s => new StreetItem(Data.ResolveBuildable(s.Type ?? "1000178"), StreetPath(s))).ToList();
            var r = await services.Build.RunAsync(island, bItems, sItems, verify, ct);
            return ToolJson.Serialize(new
            {
                island = r.Island,
                areaId = r.AreaId,
                built = r.Buildings.Count(b => b.Status == "gebaut"),
                blueprints = r.Buildings.Count(b => b.Status == "Blaupause"),
                streetsBuilt = r.Streets.Count(s => s.Status == "gebaut"),
                buildings = r.Buildings.Select(b => new
                {
                    b.Index, building = b.Name, guid = b.Guid, x = b.X, z = b.Z, rotation = b.Rotation, status = b.Status,
                    oid = b.Oid, reason = b.Reason,
                }),
                streets = r.Streets.Select(s => new { s.Index, type = s.Name, tiles = s.Tiles, built = s.Built, status = s.Status, reason = s.Reason }),
                note = r.Note,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    /// <summary>Tile-Liste aus path bzw. from/to (gerade oder L-Form: erst entlang x, dann z).</summary>
    private static List<(int X, int Z)> StreetPath(StreetInput s)
    {
        if (s.Path is { Length: > 0 })
            return s.Path.Select(p => p is { Length: 2 } ? (p[0], p[1]) : throw new ArgumentException("path: Einträge [x, z]")).ToList();
        if (s.From is not { Length: 2 } || s.To is not { Length: 2 }) throw new ArgumentException("Straße: from/to als [x, z] oder path angeben.");
        var list = new List<(int X, int Z)>();
        int x = s.From[0], z = s.From[1];
        list.Add((x, z));
        while (x != s.To[0]) { x += Math.Sign(s.To[0] - x); list.Add((x, z)); }
        while (z != s.To[1]) { z += Math.Sign(s.To[1] - z); list.Add((x, z)); }
        return list;
    }
}
