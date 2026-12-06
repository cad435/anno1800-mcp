using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SkiaSharp;

namespace Anno1800Mcp.Core;

public sealed record IslandExportResult(
    int AreaId, int Session, int Island, string? IslandName, int Width, int Height,
    int Buildings, int BuildingsWithoutSize, int StreetTiles, int RailTiles, int Crossings, int NatureObjects,
    string Png, string Text, string Json, string AnnoDesigner, Dictionary<string, string> Legend);

/// <summary>
/// 2D-Export einer Insel (Area) aus einem Welt-Abzug: PNG, Textkarte für Agenten (.txt), JSON, Anno-Designer-Layout (.ad v4).
/// Gebäude = Objekte der Area (Größe aus den Anno-Designer-Presets, bei 90°/270° Breite/Höhe getauscht),
/// Straßen = Session-Raster, Schienen = Schienenmenge der Area. Bild an der vertikalen Achse gespiegelt (wie im Spiel,
/// am Spiel geprüft 2026-11-30): Karten-X = maxX − Spiel-x, Karten-Y = Spiel-z − minZ.
/// </summary>
public static class IslandExporter
{
    // Straßen-Codes im Raster: 0x0A Feldweg, 0x0B Pflasterstraße (am Spiel geprüft); 0x0C/0x0D/0x0F Bedeutung offen.
    private static readonly Dictionary<byte, (char Ch, SKColor Color, string Text)> StreetCodes = new()
    {
        [0x0A] = ('-', new SKColor(150, 130, 100), "Feldweg"),
        [0x0B] = ('=', new SKColor(200, 200, 190), "Pflasterstraße"),
        [0x0C] = ('~', new SKColor(170, 160, 140), "Straße Typ 0x0C (Bedeutung offen)"),
        [0x0D] = ('~', new SKColor(170, 160, 140), "Straße Typ 0x0D (Bedeutung offen)"),
        [0x0F] = ('-', new SKColor(180, 200, 220), "Weg Typ 0x0F (nur Arktis, Bedeutung offen)"),
    };

    private static readonly (string Key, char Ch, string Text, SKColor Color)[] Kinds =
    [
        ("Residence", 'H', "Wohnhaus", new SKColor(220, 80, 60)),
        ("Farmfield", 'f', "Feld", new SKColor(240, 220, 120)),
        ("Farm", 'F', "Farm", new SKColor(230, 200, 60)),
        ("FreeArea", 'W', "Wald-/Freiflächenbetrieb", new SKColor(90, 170, 90)),
        ("Factory", 'P', "Produktion", new SKColor(60, 120, 220)),
        ("Slot", 'S', "Rohstoff-Slot/Mine", new SKColor(120, 90, 60)),
        ("Warehouse", 'L', "Lager/Kontor", new SKColor(0, 200, 200)),
        ("Harbor", 'K', "Hafen/Kai", new SKColor(0, 160, 220)),
        ("Market", 'M', "Markt", new SKColor(200, 60, 200)),
        ("PublicService", 'D', "Dienstleistung (Wirtshaus, Kirche …)", new SKColor(200, 60, 200)),
        ("Culture", 'C', "Kultur", new SKColor(160, 60, 220)),
        ("Guildhouse", 'G', "Zunft-/Rathaus", new SKColor(255, 140, 0)),
        ("CityInstitution", 'I', "Institution (Feuerwehr …)", new SKColor(255, 90, 90)),
        ("Powerplant", 'E', "Kraftwerk", new SKColor(255, 230, 0)),
        ("Shipyard", 'Y', "Werft", new SKColor(0, 100, 160)),
        ("Ornamental", 'o', "Ornament/Pflaster", new SKColor(150, 150, 150)),
    ];

    private sealed record Item(double X, double Z, int W, int H, int Guid, string Template, string Name, string Ident, string Icon, bool SizeKnown);

    public static IslandExportResult Export(WorldSnapshot world, GameData data, int areaId, string? islandName, string outDir, string prefix)
    {
        int session = WorldSnapshot.Session(areaId), island = WorldSnapshot.Island(areaId);
        var natureArea = (island << 6) | session; // AreaIndex 0 = Natur/unbesiedelter Teil derselben Insel
        var items = new List<Item>();
        var withoutSize = 0;
        foreach (var o in world.Objects.Where(o => o.AreaId == areaId))
        {
            var size = data.Building(o.Guid);
            int w = size?.W ?? 1, h = size?.H ?? 1;
            if (size is null) withoutSize++;
            var quarter = ((int)Math.Round(o.Rot / (Math.PI / 2)) % 4 + 4) % 4;
            if (quarter is 1 or 3) (w, h) = (h, w);
            items.Add(new Item(o.X - w / 2.0, o.Z - h / 2.0, w, h, o.Guid, data.Template(o.Guid) ?? "?", data.Name(o.Guid),
                size?.Ident ?? data.InternalName(o.Guid) ?? o.Guid.ToString(), size?.Icon ?? "", size is not null));
        }
        if (items.Count == 0) throw new ArgumentException($"Keine Gebäude in Area {areaId} (Session {session}, Insel {island}).");
        if (withoutSize == items.Count)
            throw new ArgumentException($"Area {areaId} (Session {session}, Insel {island}) enthält {items.Count} Objekte, aber kein Gebäude "
                + "mit bekannter Grundfläche – nur Deko/Props (z. B. Tempelsteine, Palmen, Mauern), keine Siedlung. Siehe 'buildings' in world_overview.");

        // Natur nur in der Nähe der Gebäude (die Natur-Area kann über die halbe Session verstreut sein)
        // Ausschnitt nach der Siedlung: Rohstoff-Slots und namenlose Deko-Objekte (über die Insel verstreut) zählen nicht mit
        var core = items.Where(i => i.Template != "?" && !i.Template.Contains("Slot", StringComparison.Ordinal)).ToList();
        if (core.Count == 0) core = items;
        double bx0 = core.Min(i => i.X) - 20, bx1 = core.Max(i => i.X + i.W) + 20;
        double bz0 = core.Min(i => i.Z) - 20, bz1 = core.Max(i => i.Z + i.H) + 20;
        items = items.Where(i => i.X + i.W >= bx0 && i.X <= bx1 && i.Z + i.H >= bz0 && i.Z <= bz1).ToList();
        var nature = world.Objects.Where(o => o.AreaId == natureArea && o.X >= bx0 && o.X <= bx1 && o.Z >= bz0 && o.Z <= bz1).ToList();
        var minX = (int)Math.Floor(Math.Min(core.Min(i => i.X), nature.Count > 0 ? nature.Min(o => o.X) : double.MaxValue)) - 2;
        var minZ = (int)Math.Floor(Math.Min(core.Min(i => i.Z), nature.Count > 0 ? nature.Min(o => o.Z) : double.MaxValue)) - 2;
        var maxX = (int)Math.Ceiling(Math.Max(core.Max(i => i.X + i.W), nature.Count > 0 ? nature.Max(o => o.X) : double.MinValue)) + 2;
        var maxZ = (int)Math.Ceiling(Math.Max(core.Max(i => i.Z + i.H), nature.Count > 0 ? nature.Max(o => o.Z) : double.MinValue)) + 2;
        int W = maxX - minX, H = maxZ - minZ;
        double Tx(double x, int w = 0) => maxX - (x + w);
        double Ty(double z) => z - minZ;

        // Straßen aus dem Session-Raster, Schienen aus der Schienenmenge der Area
        var streets = new List<(int X, int Z, byte Code)>();
        var streetSet = new HashSet<(int, int)>();
        if (world.Sessions.TryGetValue(session, out var grid))
            for (var z = minZ; z < maxZ; z++)
                for (var x = minX; x < maxX; x++)
                {
                    var code = grid.At(x, z);
                    if (StreetCodes.ContainsKey(code)) { streets.Add((x, z, code)); streetSet.Add((x, z)); }
                }
        var rails = world.Rails.TryGetValue(areaId, out var r) ? r.Where(t => t.X >= minX && t.X < maxX && t.Z >= minZ && t.Z < maxZ).ToList() : [];
        // Bahnübergang (abgeleitet): Schienen-Tile mit Straße auf beiden gegenüberliegenden Seiten
        bool Crossing(RailTile t) => (streetSet.Contains((t.X - 1, t.Z)) && streetSet.Contains((t.X + 1, t.Z)))
                                     || (streetSet.Contains((t.X, t.Z - 1)) && streetSet.Contains((t.X, t.Z + 1)));
        var crossings = rails.Where(Crossing).ToHashSet();

        Directory.CreateDirectory(outDir);
        var basePath = Path.Combine(outDir, prefix);
        var legend = new SortedDictionary<string, string>(StringComparer.Ordinal);

        // PNG (6 px je Tile)
        const int s = 6;
        using (var bmp = new SKBitmap(W * s, H * s))
        using (var canvas = new SKCanvas(bmp))
        using (var paint = new SKPaint { IsAntialias = false })
        {
            canvas.Clear(new SKColor(24, 40, 64));
            void Rect(double x, double y, double w, double h, SKColor c, SKColor? border = null)
            {
                paint.Style = SKPaintStyle.Fill; paint.Color = c;
                var rect = new SKRect((float)(x * s), (float)(y * s), (float)((x + w) * s), (float)((y + h) * s));
                canvas.DrawRect(rect, paint);
                if (border is null) return;
                paint.Style = SKPaintStyle.Stroke; paint.Color = border.Value; paint.StrokeWidth = 1;
                canvas.DrawRect(rect, paint);
            }
            foreach (var o in nature) Rect(Tx(o.X) - 0.35, Ty(o.Z) - 0.35, 0.7, 0.7, new SKColor(55, 75, 50));
            foreach (var (x, z, code) in streets) Rect(Tx(x, 1), Ty(z), 1, 1, StreetCodes[code].Color);
            foreach (var t in rails)
            {
                Rect(Tx(t.X, 1), Ty(t.Z), 1, 1, crossings.Contains(t) ? new SKColor(255, 200, 0) : new SKColor(160, 20, 20));
                Rect(Tx(t.X, 1), Ty(t.Z) + 0.42, 1, 0.16, new SKColor(60, 60, 60));
            }
            foreach (var i in items.OrderByDescending(i => i.W * i.H))
                Rect(Tx(i.X, i.W), Ty(i.Z), i.W, i.H, Kind(i.Template).Color, new SKColor(20, 20, 20));
            using var image = SKImage.FromBitmap(bmp);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(basePath + ".png", png.ToArray());
        }

        // Textkarte: 1 Zeichen = 1 Tile, gleiche Ausrichtung wie das PNG
        var map = new char[H][];
        for (var y = 0; y < H; y++) map[y] = Enumerable.Repeat(' ', W).ToArray();
        void Put(int x, int y, char c) { if (x >= 0 && y >= 0 && x < W && y < H) map[y][x] = c; }
        foreach (var o in nature) Put((int)Tx(o.X), (int)Ty(o.Z), '.');
        foreach (var (x, z, code) in streets)
        {
            var sc = StreetCodes[code];
            Put((int)Tx(x, 1), (int)Ty(z), sc.Ch);
            legend[sc.Ch.ToString()] = legend.TryGetValue(sc.Ch.ToString(), out var old) && old != sc.Text ? old + " / " + sc.Text : sc.Text;
        }
        foreach (var t in rails)
        {
            var c = crossings.Contains(t) ? '+' : '#';
            Put((int)Tx(t.X, 1), (int)Ty(t.Z), c);
            legend[c.ToString()] = c == '+' ? "Bahnübergang (Straße auf beiden Seiten)" : "Schiene";
        }
        foreach (var i in items.OrderByDescending(i => i.W * i.H))
        {
            var k = Kind(i.Template);
            legend[k.Ch.ToString()] = k.Text;
            int x0 = (int)Math.Round(Tx(i.X, i.W)), y0 = (int)Math.Round(Ty(i.Z));
            for (var y = y0; y < y0 + i.H; y++)
                for (var x = x0; x < x0 + i.W; x++) Put(x, y, k.Ch);
        }
        var txt = new StringBuilder();
        txt.AppendLine($"# Insel-Karte Area {areaId} (Session {session}, Insel {island}{(islandName is null ? "" : ", " + islandName)}) – {W}x{H} Tiles, 1 Zeichen = 1 Tile");
        txt.AppendLine("# Ausrichtung wie im Spiel (Draufsicht). Spalte = X (0 links), Zeile = Y (0 oben).");
        txt.AppendLine("# Spiel→Karte: X = maxX - 1 - Spiel-x (Tile), Y = Spiel-z - minZ (Spiel-Koordinaten = Gebäudemitte).");
        txt.AppendLine($"# minX={minX} maxX={maxX} minZ={minZ} maxZ={maxZ}");
        txt.AppendLine("# Legende: " + string.Join("  ", legend.Select(kv => $"{kv.Key}={kv.Value}")) + "  .=Natur/Baum  (leer)=frei/Wasser/unbekannt");
        txt.AppendLine($"# Straßen: {streets.Count} Tiles aus dem Session-Raster; Schienen: {rails.Count} Tiles, davon {crossings.Count} Bahnübergänge");
        txt.Append("     ");
        for (var x = 0; x < W; x++) txt.Append(x % 10 == 0 ? (char)('0' + x / 10 % 10) : ' ');
        txt.AppendLine();
        for (var y = 0; y < H; y++) txt.Append($"{y,4} ").AppendLine(new string(map[y]).TrimEnd());
        File.WriteAllText(basePath + ".txt", txt.ToString(), new UTF8Encoding(false));

        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var buildings = items.Select(i => new
        {
            name = i.Name, guid = i.Guid, template = i.Template,
            x = (int)Math.Round(Tx(i.X, i.W)), y = (int)Math.Round(Ty(i.Z)), w = i.W, h = i.H, sizeKnown = i.SizeKnown,
        }).OrderBy(b => b.y).ThenBy(b => b.x);
        File.WriteAllText(basePath + ".json", JsonSerializer.Serialize(new
        {
            areaId, session, island, islandName, width = W, height = H,
            coords = "x/y = linke obere Ecke in Karten-Tiles (wie .txt/.png), w/h = Größe in Tiles",
            transform = new { minX, maxX, minZ, maxZ, mirroredX = true, flippedZ = false },
            streets = streets.Select(t => new { x = (int)Tx(t.X, 1), y = (int)Ty(t.Z), code = t.Code }),
            rails = rails.Select(t => new { x = (int)Tx(t.X, 1), y = (int)Ty(t.Z), crossing = crossings.Contains(t), flags = t.Flags }),
            buildings,
        }, jsonOptions), new UTF8Encoding(false));

        // Anno-Designer-Layout v4 (Gebäude + Straßen)
        var adObjects = items.Select(i =>
        {
            var c = Kind(i.Template).Color;
            return (object)new Dictionary<string, object>
            {
                ["Identifier"] = i.Ident, ["Label"] = i.Name,
                ["Position"] = $"{(int)Math.Round(Tx(i.X, i.W))},{(int)Math.Round(Ty(i.Z))}", ["Size"] = $"{i.W},{i.H}",
                ["Icon"] = i.Icon, ["Template"] = i.Template,
                ["Color"] = new Dictionary<string, int> { ["A"] = 255, ["R"] = c.Red, ["G"] = c.Green, ["B"] = c.Blue },
                ["Borderless"] = false, ["Road"] = false, ["Radius"] = 0.0, ["InfluenceRange"] = 0.0, ["PavedStreet"] = false,
            };
        }).Concat(streets.Select(t => (object)new Dictionary<string, object>
        {
            ["Identifier"] = t.Code == 0x0B ? "Road_Paved" : "Road_Dirt", ["Label"] = "",
            ["Position"] = $"{(int)Tx(t.X, 1)},{(int)Ty(t.Z)}", ["Size"] = "1,1", ["Icon"] = "", ["Template"] = "Road",
            ["Color"] = new Dictionary<string, int> { ["A"] = 255, ["R"] = StreetCodes[t.Code].Color.Red, ["G"] = StreetCodes[t.Code].Color.Green, ["B"] = StreetCodes[t.Code].Color.Blue },
            ["Borderless"] = true, ["Road"] = true, ["Radius"] = 0.0, ["InfluenceRange"] = 0.0, ["PavedStreet"] = t.Code == 0x0B,
        })).ToList();
        File.WriteAllText(basePath + ".ad", JsonSerializer.Serialize(new { FileVersion = 4, Objects = adObjects }, jsonOptions), new UTF8Encoding(false));

        return new IslandExportResult(areaId, session, island, islandName, W, H, items.Count, withoutSize, streets.Count, rails.Count,
            crossings.Count, nature.Count, basePath + ".png", basePath + ".txt", basePath + ".json", basePath + ".ad",
            new Dictionary<string, string>(legend));
    }

    /// <summary>Gebäudeart (Zeichen + Text) nach Template, wie in Textkarte und Legende.</summary>
    public static (char Ch, string Text) KindOf(string template) { var k = Kind(template); return (k.Ch, k.Text); }

    private static (char Ch, string Text, SKColor Color) Kind(string template)
    {
        foreach (var k in Kinds)
            if (template.Contains(k.Key, StringComparison.Ordinal)) return (k.Ch, k.Text, k.Color);
        return ('?', "sonstiges Gebäude", new SKColor(110, 110, 110));
    }
}
