using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Anno1800Mcp.Core;

/// <summary>Gebäude bauen: X/Z = kleinste Tile-Ecke der Fläche (wie island_map), Drehung 0/90/180/270.</summary>
public sealed record BuildItem(int Guid, int X, int Z, int Rotation);

/// <summary>Straße (Feldweg, Pflaster …) entlang zusammenhängender Tiles (4er-Nachbarschaft).</summary>
public sealed record StreetItem(int Guid, List<(int X, int Z)> Path);

public sealed record BuildItemResult(int Index, int Guid, string Name, int X, int Z, int Rotation, string Status, ulong? Oid, string? Reason);
public sealed record StreetItemResult(int Index, int Guid, string Name, int Tiles, int Built, string Status, string? Reason);
public sealed record BuildResult(string Island, int AreaId, List<BuildItemResult> Buildings, List<StreetItemResult> Streets, string? Note);

/// <summary>
/// Bauen ohne Maus (docs: CLAUDE.md „Bauen ohne Maus“): Die App erzeugt Python-Skripte, die Lua-Bridge setzt den
/// Bau-Modus (game.startBuild) und startet sie im Spiel-Thread (console.startScript). Die Skripte spielen Eingaben über
/// den Replay-Player ab: Gebäude = Ereignis 2 (loslassen) auf der Gebäudemitte mit Drehung im Bogenmaß; Straßen =
/// 1 (drücken) → 3 (bewegen) → 2 (loslassen) mit der Tile-Liste, je in eigenen Ticks. Spielregeln (Kosten, Baugrund)
/// gelten wie bei einem Klick. Vorher Platzprüfung, nachher Kontrolle über den Speicher-Abzug der Hook-DLL.
/// </summary>
public sealed class BuildService(AnnoPaths paths, WorldService world, LuaLibrary lua, IslandDirectory islands, GameData data, ActivityLog log)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Schalter in der App (Status → Spiel). Aus = Bau-Werkzeuge verweigern. Nicht gespeichert.</summary>
    public bool Enabled { get; set; }

    private string Dir => Path.Combine(paths.BridgeDir, "build");

    public async Task<BuildResult> RunAsync(string island, IReadOnlyList<BuildItem> buildings, IReadOnlyList<StreetItem> streets,
        bool verify, CancellationToken ct)
    {
        if (!Enabled)
            throw new InvalidOperationException("Bauen ist in der App ausgeschaltet (Reiter Status → „Bauen erlauben“). "
                + "Nur im Testspielstand einschalten.");
        if (buildings.Count + streets.Count == 0) throw new ArgumentException("Nichts zu bauen.");
        if (buildings.Count + streets.Count > 300) throw new ArgumentException("Höchstens 300 Einträge je Aufruf.");

        await _gate.WaitAsync(ct);
        try
        {
            var (list, _, luaError) = await islands.GetAsync(false, ct);
            if (luaError is not null) throw new InvalidOperationException("Lua-Bridge nicht erreichbar: " + luaError);
            var info = IslandDirectory.Resolve(list, island);
            if (info.Own != true) throw new InvalidOperationException($"{info.Label} ist keine eigene Insel.");
            var active = await lua.CallAsync("g_McpLib.activeSession()", TimeSpan.FromSeconds(5), ct);
            if (active.ValueKind != JsonValueKind.Number || active.GetInt32() != info.Session)
                throw new InvalidOperationException($"{info.SessionName} ist nicht die aktive Session. Bauen geht nur dort, wo die Kamera ist.");

            var before = await world.GetAsync(TimeSpan.FromSeconds(15), ct);
            var grid = new IslandGrid(before, data, info.AreaId);
            var plannedStreets = new HashSet<(int, int)>();   // Straßen dürfen sich kreuzen, Gebäude nichts überdecken
            var plannedBuildings = new HashSet<(int, int)>();

            // Straßen prüfen und in gerade Züge zerlegen
            var sRes = new List<StreetItemResult>();
            var sOk = new List<(int Index, StreetItem Item, List<List<(int X, int Z)>> Runs)>();
            for (var i = 0; i < streets.Count; i++)
            {
                var s = streets[i];
                var name = data.Name(s.Guid);
                string? reason = null;
                if (data.Template(s.Guid) != "Street") reason = "keine Straße (Gebäude über 'buildings')";
                else if (s.Path.Count < 2) reason = "Pfad braucht mindestens 2 Tiles";
                else if (s.Path.Zip(s.Path.Skip(1)).Any(p => Math.Abs(p.First.X - p.Second.X) + Math.Abs(p.First.Z - p.Second.Z) != 1))
                    reason = "Pfad nicht zusammenhängend (Nachbar-Tiles in x oder z)";
                else reason = Blocked(s.Path, grid, plannedBuildings, null, streetsOk: true);
                if (reason is null) { foreach (var t in s.Path) plannedStreets.Add(t); sOk.Add((i, s, Runs(s.Path))); }
                else sRes.Add(new StreetItemResult(i, s.Guid, name, s.Path.Count, 0, "übersprungen", reason));
            }

            // Gebäude prüfen
            var bRes = new List<BuildItemResult>();
            var bOk = new List<(int Index, BuildItem Item, double Cx, double Cz)>();
            for (var i = 0; i < buildings.Count; i++)
            {
                var b = buildings[i];
                var name = data.Name(b.Guid);
                string? reason = null;
                double cx = 0, cz = 0;
                if (data.Building(b.Guid) is not { } size) reason = "keine Grundfläche bekannt (Straßen über 'streets')";
                else if (b.Rotation is not (0 or 90 or 180 or 270)) reason = "Drehung nur 0, 90, 180 oder 270";
                else
                {
                    var (w, h) = IslandGrid.Rotated(size, b.Rotation);
                    var tiles = Tiles(b.X, b.Z, w, h).ToList();
                    reason = Blocked(tiles, grid, plannedBuildings, plannedStreets, streetsOk: false);
                    if (reason is null) { foreach (var t in tiles) plannedBuildings.Add(t); cx = b.X + w / 2.0; cz = b.Z + h / 2.0; }
                }
                if (reason is null) bOk.Add((i, b, cx, cz));
                else bRes.Add(new BuildItemResult(i, b.Guid, name, b.X, b.Z, b.Rotation, "übersprungen", null, reason));
            }

            // Skripte erzeugen und per Lua-Job abspielen
            string? note = null;
            if (bOk.Count + sOk.Count > 0)
            {
                Directory.CreateDirectory(Dir);
                foreach (var f in Directory.GetFiles(Dir)) File.Delete(f);
                var resultFile = Path.Combine(Dir, "result.txt");
                var plan = new StringBuilder("{");
                var n = 0;
                foreach (var g in sOk.GroupBy(x => x.Item.Guid))
                {
                    var scripts = new List<string>();
                    foreach (var (index, _, runs) in g)
                        foreach (var run in runs)
                            foreach (var (ev, at) in new[] { (1, run[0]), (3, run[^1]), (2, run[^1]) })
                            {
                                var file = Path.Combine(Dir, $"s{n++}.py");
                                File.WriteAllText(file, StreetScript(index, ev, at, run, resultFile), new UTF8Encoding(false));
                                scripts.Add(LuaPath(file));
                            }
                    plan.Append($"{{guid={g.Key},street=true,wait=3,scripts={{{string.Join(",", scripts)}}}}},");
                }
                foreach (var g in bOk.GroupBy(x => x.Item.Guid))
                {
                    var file = Path.Combine(Dir, $"b{n++}.py");
                    File.WriteAllText(file, BuildingScript(g.Select(x => (x.Index, x.Cx, x.Cz, x.Item.Rotation)), resultFile), new UTF8Encoding(false));
                    plan.Append($"{{guid={g.Key},street=false,wait=4,scripts={{{LuaPath(file)}}}}},");
                }
                plan.Append('}');
                var runsTotal = sOk.Sum(x => x.Runs.Count);
                log.Add("Bauen", $"{info.Label}: {bOk.Count} Gebäude, {sOk.Count} Straßen ({runsTotal} Züge)");
                var r = await lua.RunJobAsync($"g_McpLib.build({plan})", TimeSpan.FromSeconds(30 + runsTotal * 2), ct);
                if (r.ValueKind == JsonValueKind.Array)
                    foreach (var e in r.EnumerateArray())
                        if (e.TryGetProperty("error", out var err)) note = (note is null ? "" : note + " ") + err.GetString();
                var pyErrors = File.Exists(resultFile)
                    ? File.ReadAllLines(resultFile).Where(l => l.Contains(" ERR ", StringComparison.Ordinal)).ToList()
                    : [];
                if (pyErrors.Count > 0) note = (note is null ? "" : note + " ") + "Python: " + string.Join(" | ", pyErrors.Take(5));
            }

            // Nachkontrolle aus dem Speicher
            if (verify && bOk.Count + sOk.Count > 0)
            {
                var after = await world.GetAsync(TimeSpan.Zero, ct);
                var fresh = after.Objects.Where(o => o.AreaId == info.AreaId).ToList();
                var hits = bOk.Select(x => fresh.FirstOrDefault(o => o.Guid == x.Item.Guid && Math.Abs(o.X - x.Cx) < 0.05 && Math.Abs(o.Z - x.Cz) < 0.05)).ToList();
                var blueprints = await BlueprintOidsAsync(info.AreaId, hits.OfType<WorldObject>(), ct);
                for (var k = 0; k < bOk.Count; k++)
                {
                    var (index, b, _, _) = bOk[k];
                    var hit = hits[k];
                    bRes.Add(hit is null
                        ? new BuildItemResult(index, b.Guid, data.Name(b.Guid), b.X, b.Z, b.Rotation, "abgelehnt", null,
                            "vom Spiel nicht gebaut (Baugrund, Einflussbereich, Küste …)")
                        : blueprints?.Contains(hit.Oid) == true
                            ? new BuildItemResult(index, b.Guid, data.Name(b.Guid), b.X, b.Z, b.Rotation, "Blaupause", hit.Oid,
                                "nur geplant: Baumaterial fehlt, das Spiel baut es, sobald es da ist")
                            : new BuildItemResult(index, b.Guid, data.Name(b.Guid), b.X, b.Z, b.Rotation, "gebaut", hit.Oid, null));
                }
                after.Sessions.TryGetValue(info.Session, out var g2);
                foreach (var (index, s, _) in sOk)
                {
                    var built = s.Path.Count(t => g2 is not null && IslandGrid.IsStreet(g2.At(t.X, t.Z)));
                    sRes.Add(new StreetItemResult(index, s.Guid, data.Name(s.Guid), s.Path.Count, built,
                        built == s.Path.Count ? "gebaut" : built == 0 ? "abgelehnt" : "teilweise", null));
                }
            }
            else
            {
                bRes.AddRange(bOk.Select(x => new BuildItemResult(x.Index, x.Item.Guid, data.Name(x.Item.Guid), x.Item.X, x.Item.Z, x.Item.Rotation, "abgeschickt", null, null)));
                sRes.AddRange(sOk.Select(x => new StreetItemResult(x.Index, x.Item.Guid, data.Name(x.Item.Guid), x.Item.Path.Count, 0, "abgeschickt", null)));
            }
            log.Add("Bauen", $"{info.Label}: gebaut {bRes.Count(b => b.Status == "gebaut")}/{buildings.Count} Gebäude, "
                + $"{sRes.Count(s => s.Status == "gebaut")}/{streets.Count} Straßen");
            return new BuildResult(info.Label, info.AreaId, bRes.OrderBy(b => b.Index).ToList(), sRes.OrderBy(s => s.Index).ToList(), note);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Welche der Objekte sind Blaupausen (gesetzt, aber mangels Baumaterial noch nicht gebaut)? Lua-Eigenschaft
    /// IsBlueprunt, nur in der aktiven Session; null wenn nicht lesbar (andere Session, Bridge aus).
    /// </summary>
    public async Task<HashSet<ulong>?> BlueprintOidsAsync(int areaId, IEnumerable<WorldObject> objects, CancellationToken ct)
    {
        var ids = objects.Where(o => o.AreaId == areaId && (o.Oid >> 48) == 0).Select(o => (uint)(o.Oid & 0xFFFFFFFF)).Distinct().ToList();
        if (ids.Count == 0) return [];
        try
        {
            var r = await lua.CallAsync($"g_McpLib.blueprints({areaId}, {{{string.Join(",", ids)}}})", TimeSpan.FromSeconds(20), ct);
            if (r.ValueKind != JsonValueKind.Object || r.TryGetProperty("skipped", out _)) return null;
            var set = new HashSet<ulong>();
            if (r.TryGetProperty("ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var e in arr.EnumerateArray()) set.Add(((ulong)(uint)areaId << 32) | (ulong)e.GetInt64());
            return set;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            log.Add("Bauen", "Blaupausen nicht lesbar: " + ex.Message);
            return null;
        }
    }

    private static IEnumerable<(int, int)> Tiles(int x0, int z0, int w, int h)
    {
        for (var x = x0; x < x0 + w; x++)
            for (var z = z0; z < z0 + h; z++)
                yield return (x, z);
    }

    private string? Blocked(IEnumerable<(int X, int Z)> tiles, IslandGrid grid, HashSet<(int, int)> plannedBuildings,
        HashSet<(int, int)>? plannedStreets, bool streetsOk)
    {
        foreach (var (x, z) in tiles)
        {
            if (grid.BuildingAt(x, z) is { } fp) return $"Tile {x}/{z} belegt durch {data.Name(fp.Obj.Guid)}";
            if (!streetsOk && IslandGrid.IsStreet(grid.TileAt(x, z))) return $"Tile {x}/{z} ist Straße";
            if (plannedBuildings.Contains((x, z))) return $"Tile {x}/{z} überschneidet sich mit einem Gebäude dieses Aufrufs";
            if (plannedStreets?.Contains((x, z)) == true) return $"Tile {x}/{z} liegt auf einer Straße dieses Aufrufs";
        }
        return null;
    }

    /// <summary>Pfad in gerade Züge zerlegen (Knick-Tile gehört zu beiden Zügen).</summary>
    private static List<List<(int X, int Z)>> Runs(List<(int X, int Z)> path)
    {
        var runs = new List<List<(int X, int Z)>>();
        var cur = new List<(int X, int Z)> { path[0] };
        for (var i = 1; i < path.Count; i++)
        {
            if (cur.Count >= 2)
            {
                bool alongX = cur[1].X != cur[0].X, stepX = path[i].X != cur[^1].X;
                if (alongX != stepX) { runs.Add(cur); cur = [cur[^1]]; }
            }
            cur.Add(path[i]);
        }
        runs.Add(cur);
        return runs;
    }

    private static string F(double v) => v.ToString("0.0###", CultureInfo.InvariantCulture);
    private static string PyPath(string p) => p.Replace('\\', '/');
    private static string LuaPath(string p) => "\"" + PyPath(p).Replace("\"", "\\\"") + "\"";

    private static string BuildingScript(IEnumerable<(int Index, double Cx, double Cz, int Rot)> items, string resultFile)
    {
        var rows = string.Join(", ", items.Select(i => $"({i.Index}, {F(i.Cx)}, {F(i.Cz)}, {F(i.Rot * Math.PI / 180)})"));
        return $$"""
            # Anno1800Mcp: Gebaeude setzen (automatisch erzeugt). Ereignis 2 = loslassen auf der Gebaeudemitte, Drehung in rad.
            import sys, __main__
            R = sys.modules["rdmath"]
            S = __main__.session
            out = []
            for i, cx, cz, rot in [{{rows}}]:
                try:
                    S.executeBuildModeEvent(R.Point(int(cx), int(cz)), 2, 0, R.Vector3(cx, 1.0, cz), False, R.Vector2(cx, cz), rot)
                    out.append("b%d ok" % i)
                except Exception as e:
                    out.append("b%d ERR %s" % (i, str(e).replace("\n", " ")))
            with open("{{PyPath(resultFile)}}", "a") as f:
                f.write("\n".join(out) + "\n")
            """;
    }

    private static string StreetScript(int index, int ev, (int X, int Z) at, List<(int X, int Z)> run, string resultFile)
    {
        var path = string.Join(", ", run.Select(t => $"R.Point({t.X}, {t.Z})"));
        return $$"""
            # Anno1800Mcp: Strassenzug (automatisch erzeugt). Ereignis 1 = druecken, 3 = bewegen, 2 = loslassen.
            import sys, __main__
            R = sys.modules["rdmath"]
            try:
                __main__.session.executeBuildStreetEvent(R.Point({{at.X}}, {{at.Z}}), {{ev}}, 0, R.Vector3({{F(at.X + 0.5)}}, 1.0, {{F(at.Z + 0.5)}}), 0, False, [{{path}}], [])
                msg = "s{{index}}/{{ev}} ok"
            except Exception as e:
                msg = "s{{index}}/{{ev}} ERR " + str(e).replace("\n", " ")
            with open("{{PyPath(resultFile)}}", "a") as f:
                f.write(msg + "\n")
            """;
    }
}
