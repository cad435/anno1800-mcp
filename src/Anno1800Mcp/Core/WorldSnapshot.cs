namespace Anno1800Mcp.Core;

/// <summary>Spielobjekt aus dem Speicher (Position = Gebäudemitte, Drehung im Bogenmaß).</summary>
public sealed record WorldObject(ulong Oid, int Guid, float X, float Y, float Z, float Rot)
{
    public int AreaId => (int)((Oid >> 32) & 0xFFFF);
}

/// <summary>Straßen-/Belegungsraster einer Session, 1 Byte je Tile, Index z·Breite + x (Objektkoordinaten).</summary>
public sealed class SessionGrid(int sessionId, int guid, int width, int height, byte[] tiles)
{
    public int SessionId { get; } = sessionId;
    public int Guid { get; } = guid;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Tiles { get; } = tiles;

    public byte At(int x, int z) => x >= 0 && z >= 0 && x < Width && z < Height ? Tiles[z * Width + x] : (byte)0;
}

public sealed record RailTile(int X, int Z, uint Flags);

/// <summary>
/// Welt-Abzug der Proxy-DLL (Befehl <c>world</c> → <c>mcp-bridge\world.bin</c>): Gebäude, Raster aller Sessions,
/// Schienen aller Areas. Format siehe hook/proxy/proxy.cpp (DumpWorld) und docs/Hook_Konzept.md.
/// </summary>
public sealed class WorldSnapshot
{
    public DateTime Time { get; init; }
    public uint ExeTimestamp { get; init; }
    public List<WorldObject> Objects { get; } = [];
    public Dictionary<int, SessionGrid> Sessions { get; } = [];
    public Dictionary<int, List<RailTile>> Rails { get; } = [];

    public static WorldSnapshot Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "AWLD") throw new InvalidDataException("world.bin: falsche Kennung");
        var version = r.ReadUInt32();
        if (version != 1) throw new InvalidDataException($"world.bin: Version {version} unbekannt");
        var snap = new WorldSnapshot { Time = File.GetLastWriteTime(path), ExeTimestamp = r.ReadUInt32() };

        var nObjects = r.ReadUInt32();
        for (var i = 0; i < nObjects; i++)
        {
            var oid = r.ReadUInt64();
            r.ReadUInt64(); // Adresse
            var guid = r.ReadUInt32();
            float x = r.ReadSingle(), y = r.ReadSingle(), z = r.ReadSingle(), rot = r.ReadSingle();
            if (x is >= -1 and < 10000 && z is >= -1 and < 10000)
                snap.Objects.Add(new WorldObject(oid, (int)guid, x, y, z, rot));
        }

        var nSessions = r.ReadUInt32();
        for (var s = 0; s < nSessions; s++)
        {
            int sid = r.ReadUInt16(); r.ReadUInt16();
            int guid = (int)r.ReadUInt32(), width = (int)r.ReadUInt32(), height = (int)r.ReadUInt32(), perRow = (int)r.ReadUInt32();
            var nBlocks = r.ReadUInt32();
            var tiles = new byte[width * height];
            for (var b = 0; b < nBlocks; b++)
            {
                var index = (int)r.ReadUInt32();
                var block = r.ReadBytes(256);
                int bx = index % perRow, bz = index / perRow;
                for (var row = 0; row < 16; row++)
                    Buffer.BlockCopy(block, row * 16, tiles, (bz * 16 + row) * width + bx * 16, 16);
            }
            snap.Sessions[sid] = new SessionGrid(sid, guid, width, height, tiles);
        }

        var nAreas = r.ReadUInt32();
        for (var a = 0; a < nAreas; a++)
        {
            int aid = r.ReadUInt16(); r.ReadUInt16();
            var n = r.ReadUInt32();
            var list = new List<RailTile>((int)n);
            for (var i = 0; i < n; i++) list.Add(new RailTile(r.ReadInt32(), r.ReadInt32(), r.ReadUInt32()));
            snap.Rails[aid] = list;
        }
        return snap;
    }

    public static int Session(int areaId) => areaId & 0x3F;
    public static int Island(int areaId) => (areaId >> 6) & 0x7F;
    public static int AreaIndex(int areaId) => areaId >> 13;
}

/// <summary>Holt Welt-Abzüge über die Hook-DLL und hält den letzten kurz vor (ein Abzug dauert ~6 s).</summary>
public sealed class WorldService(AnnoPaths paths, HookClient hook, ActivityLog log)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WorldSnapshot? _last;
    private DateTime _lastAt;

    public async Task<WorldSnapshot> GetAsync(TimeSpan maxAge, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_last is not null && DateTime.UtcNow - _lastAt <= maxAge) return _last;
            var reply = await hook.CallAsync("world", TimeSpan.FromSeconds(90), ct);
            log.Add("Hook", $"world: {reply}");
            if (!reply.StartsWith("ok", StringComparison.Ordinal)) throw new InvalidOperationException($"Hook-DLL: {reply}");
            _last = WorldSnapshot.Load(Path.Combine(paths.BridgeDir, "world.bin"));
            _lastAt = DateTime.UtcNow;
            return _last;
        }
        finally
        {
            _gate.Release();
        }
    }
}
