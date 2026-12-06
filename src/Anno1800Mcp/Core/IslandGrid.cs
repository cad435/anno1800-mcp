namespace Anno1800Mcp.Core;

/// <summary>Gebäudefläche in Tiles: kleinste Ecke (X0/Z0), Größe nach Drehung, Drehung in Grad (0/90/180/270).</summary>
public sealed record Footprint(WorldObject Obj, int X0, int Z0, int W, int H, int RotDeg);

/// <summary>
/// Belegung einer Insel aus dem Speicher-Abzug: Gebäudeflächen (Mitte + Drehung + Größe aus den Spieldaten) und
/// Straßen-Tiles aus dem Session-Raster. Grundlage für island_map und die Platzprüfung beim Bauen.
/// </summary>
public sealed class IslandGrid
{
    private readonly Dictionary<(int X, int Z), Footprint> _occupied = [];
    private readonly SessionGrid? _grid;

    public int AreaId { get; }
    public List<Footprint> Buildings { get; } = [];

    public IslandGrid(WorldSnapshot snap, GameData data, int areaId)
    {
        AreaId = areaId;
        snap.Sessions.TryGetValue(WorldSnapshot.Session(areaId), out _grid);
        foreach (var o in snap.Objects.Where(o => o.AreaId == areaId))
        {
            if (data.Building(o.Guid) is not { } size) continue;   // Deko ohne Grundfläche
            var rot = RotDeg(o.Rot);
            var (w, h) = Rotated(size, rot);
            var fp = new Footprint(o, (int)Math.Floor(o.X - w / 2.0 + 0.01), (int)Math.Floor(o.Z - h / 2.0 + 0.01), w, h, rot);
            Buildings.Add(fp);
            for (var x = fp.X0; x < fp.X0 + w; x++)
                for (var z = fp.Z0; z < fp.Z0 + h; z++)
                    _occupied[(x, z)] = fp;
        }
    }

    /// <summary>Drehung im Bogenmaß → 0/90/180/270.</summary>
    public static int RotDeg(float rot) => ((int)Math.Round(rot / (Math.PI / 2)) % 4 + 4) % 4 * 90;

    /// <summary>Größe nach Drehung: bei 90/270 sind Breite (x) und Tiefe (z) vertauscht.</summary>
    public static (int W, int H) Rotated(BuildingSize size, int rotDeg) => rotDeg is 90 or 270 ? (size.H, size.W) : (size.W, size.H);

    public static bool IsStreet(byte code) => code is 0x0A or 0x0B or 0x0C or 0x0D or 0x0F;

    public Footprint? BuildingAt(int x, int z) => _occupied.GetValueOrDefault((x, z));

    /// <summary>Code des Session-Rasters (0 = nichts, 0x0A Feldweg, 0x0B Pflaster, sonst unklar).</summary>
    public byte TileAt(int x, int z) => _grid?.At(x, z) ?? 0;

    /// <summary>Ausschnitt um die Siedlung (ohne Rohstoff-Slots und Deko), mit Rand.</summary>
    public (int X0, int Z0, int X1, int Z1)? SettlementBounds(GameData data, int margin)
    {
        var core = Buildings.Where(b => !(data.Template(b.Obj.Guid) ?? "Slot").Contains("Slot", StringComparison.Ordinal)).ToList();
        if (core.Count == 0) core = Buildings;
        if (core.Count == 0) return null;
        return (core.Min(b => b.X0) - margin, core.Min(b => b.Z0) - margin,
                core.Max(b => b.X0 + b.W) - 1 + margin, core.Max(b => b.Z0 + b.H) - 1 + margin);
    }
}
