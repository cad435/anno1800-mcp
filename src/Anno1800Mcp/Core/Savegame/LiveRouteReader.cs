using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Anno1800Mcp.Core.Savegame;

/// <summary>Nur-Lese-Zugriff auf den Speicher von Anno1800.exe (ReadProcessMemory, PROCESS_VM_READ).</summary>
public sealed class GameMemory : IDisposable
{
    private const uint ProcessVmRead = 0x0010, ProcessQueryInformation = 0x0400;
    private readonly IntPtr _h;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    public GameMemory(int pid)
    {
        _h = OpenProcess(ProcessVmRead | ProcessQueryInformation, false, pid);
        if (_h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Anno-Prozess nicht lesbar");
    }

    public static GameMemory? OpenGame()
    {
        var p = Process.GetProcessesByName("Anno1800").FirstOrDefault();
        return p is null ? null : new GameMemory(p.Id);
    }

    /// <summary>Liest len Bytes; null, wenn der Bereich nicht (mehr) lesbar ist.</summary>
    public byte[]? Read(ulong addr, int len)
    {
        if (addr < 0x10000 || len <= 0 || len > 1 << 24) return null;
        var buf = new byte[len];
        return ReadProcessMemory(_h, (IntPtr)(long)addr, buf, len, out var n) && (long)n == len ? buf : null;
    }

    public ulong U64(ulong addr) => Read(addr, 8) is { } b ? BitConverter.ToUInt64(b) : 0;

    /// <summary>MSVC std::wstring (16 Byte Puffer/Zeiger, +16 Länge, +24 Kapazität) aus einem gelesenen Block.</summary>
    public string? WString(byte[] blk, int off)
    {
        var len = BitConverter.ToInt64(blk, off + 16);
        var cap = BitConverter.ToInt64(blk, off + 24);
        if (len < 0 || len > 500 || cap < len || cap > 5000) return null;
        if (cap <= 7) return Encoding.Unicode.GetString(blk, off, (int)len * 2);
        return Read(BitConverter.ToUInt64(blk, off), (int)len * 2) is { } s ? Encoding.Unicode.GetString(s) : null;
    }

    public void Dispose() => CloseHandle(_h);
}

/// <summary>
/// Handelsrouten LIVE aus dem Speicher (nur lesend; belegt 07.12. an Exe TimeDateStamp 1731334369):
/// Routen-Verwalter (Kennung Exe+0x50e9a48) → Map RouteID→Route* (+0x80 Kopf, +0x88 Anzahl; Knoten +0x00 next, +0x10 Schlüssel,
/// +0x18 Route*). Route (Exe+0x513e470): +0x0C ID, +0x18 Name (wstring), +0x38/+0x40 vector&lt;Station*&gt;, +0x50/+0x58
/// vector&lt;u64 Meta-ID&gt; Schiffe. Station (Exe+0x513e440): +0x0C StationID, +0x10 AreaID, +0x18/+0x20 vector&lt;Auftrag*&gt;.
/// Auftrag (Exe+0x513e428): +0x10 Ware, +0x14 laden (Byte), +0x18 Menge, +0x1C Slot.
/// Historie je Insel (Exe+0x516f900, 0x168 Byte): +0x15C AreaID, +0x110 Kopf / +0x118 Anzahl der Map RouteID→vector&lt;Eintrag*&gt;
/// (Knoten +0x10 Schlüssel, +0x18/+0x20 vector). Eintrag: +0x08/+0x10 vector Waren (12 Byte: Ware, Menge, ?), +0x20 Schiffstyp,
/// +0x28 Zeit ms, +0x30 fertig (Byte), +0x34 RouteID, +0x38 Name.
/// Die Kennungen findet die DLL (objects), das Ablaufen geschieht per ReadProcessMemory.
/// </summary>
public sealed class LiveRouteReader(HookClient hook, AnnoPaths paths, ActivityLog log)
{
    private const ulong ManagerRva = 0x50e9a48, HistoryRva = 0x516f900;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ulong _exeBase, _manager;
    private List<ulong> _histories = [];

    public async Task<SaveTradeData> ReadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var mem = GameMemory.OpenGame() ?? throw new InvalidOperationException("Anno 1800 läuft nicht.");
            if (_exeBase == 0) _exeBase = await ExeBaseAsync(ct);
            if (_manager == 0 || mem.U64(_manager) != _exeBase + ManagerRva || !ManagerOk(mem, _manager))
                _manager = (await ObjectsAsync(ManagerRva, ct)).FirstOrDefault(a => ManagerOk(mem, a));
            if (_manager == 0) throw new InvalidOperationException("Routen-Verwalter im Speicher nicht gefunden.");
            if (_histories.Count == 0 || _histories.Any(h => mem.U64(h) != _exeBase + HistoryRva))
                _histories = (await ObjectsAsync(HistoryRva, ct)).Where(a => HistoryOk(mem, a)).ToList();

            var sw = Stopwatch.StartNew();
            var routes = ReadRoutes(mem);
            var history = ReadHistory(mem);
            var now = history.Count > 0 ? history.Max(h => h.TimeMs) : 0;
            log.Add("Routen live", $"{routes.Count} Routen, {history.Count} Lieferungen aus {_histories.Count} Inseln ({sw.ElapsedMilliseconds} ms)");
            var ships = routes.SelectMany(r => r.ShipIds.Select(id => new RouteShip(id, 0, null, r.Id, [], 1, 0))).ToList();
            return new SaveTradeData("live", DateTime.Now, now, routes, ships, history, new Dictionary<int, IReadOnlyList<ResidenceConsumption>>());
        }
        finally { _gate.Release(); }
    }

    private static bool ManagerOk(GameMemory mem, ulong a) =>
        mem.Read(a + 0x80, 16) is { } b && BitConverter.ToUInt64(b, 8) is > 0 and < 100000 && mem.Read(BitConverter.ToUInt64(b, 0), 8) is not null;

    private static bool HistoryOk(GameMemory mem, ulong a) =>
        mem.Read(a + 0x110, 16) is { } b && BitConverter.ToUInt64(b, 8) < 100000 && mem.Read(BitConverter.ToUInt64(b, 0), 8) is not null
        && mem.Read(a + 0x15C, 4) is not null;

    private List<TradeRouteInfo> ReadRoutes(GameMemory mem)
    {
        var routes = new List<TradeRouteInfo>();
        var head = mem.U64(_manager + 0x80);
        var node = mem.U64(head);                       // erster Knoten = next des Kopfs
        for (var guard = 0; node != 0 && node != head && guard < 5000; guard++)
        {
            var n = mem.Read(node, 0x20);
            if (n is null) break;
            var key = BitConverter.ToInt32(n, 0x10);
            var rp = BitConverter.ToUInt64(n, 0x18);
            if (mem.Read(rp, 0x68) is { } r && BitConverter.ToInt32(r, 0x0C) == key)
            {
                var name = mem.WString(r, 0x18) ?? "";
                var ships = U64s(mem, BitConverter.ToUInt64(r, 0x50), BitConverter.ToUInt64(r, 0x58)).Select(x => (long)x).ToList();
                var stations = new List<RouteStation>();
                foreach (var sp in U64s(mem, BitConverter.ToUInt64(r, 0x38), BitConverter.ToUInt64(r, 0x40)))
                {
                    if (mem.Read(sp, 0x30) is not { } s) continue;
                    var goods = new List<RouteGood>();
                    foreach (var gp in U64s(mem, BitConverter.ToUInt64(s, 0x18), BitConverter.ToUInt64(s, 0x20)))
                        if (mem.Read(gp, 0x20) is { } g && BitConverter.ToInt32(g, 0x10) is var prod and > 0)
                            goods.Add(new RouteGood(prod, BitConverter.ToInt32(g, 0x18), g[0x14] != 0, BitConverter.ToInt32(g, 0x1C)));
                    stations.Add(new RouteStation(BitConverter.ToInt32(s, 0x0C), BitConverter.ToUInt16(s, 0x10), goods));   // AreaID 16 Bit, Rest Müll
                }
                routes.Add(new TradeRouteInfo(key, name, ships, stations));
            }
            node = BitConverter.ToUInt64(n, 0);
        }
        return routes;
    }

    private List<RouteHistoryEntry> ReadHistory(GameMemory mem)
    {
        var list = new List<RouteHistoryEntry>();
        foreach (var h in _histories)
        {
            if (mem.Read(h + 0x110, 16) is not { } hb || mem.Read(h + 0x15C, 4) is not { } ab) continue;
            var area = (int)BitConverter.ToUInt16(ab, 0);                    // AreaID 16 Bit
            var head = BitConverter.ToUInt64(hb, 0);
            var node = mem.U64(head);
            for (var guard = 0; node != 0 && node != head && guard < 5000; guard++)
            {
                var n = mem.Read(node, 0x28);
                if (n is null) break;
                var route = BitConverter.ToInt32(n, 0x10);
                foreach (var ep in U64s(mem, BitConverter.ToUInt64(n, 0x18), BitConverter.ToUInt64(n, 0x20)))
                {
                    if (mem.Read(ep, 0x58) is not { } e || BitConverter.ToInt32(e, 0x34) != route) continue;
                    var goods = new List<(int, int)>();
                    ulong gb = BitConverter.ToUInt64(e, 0x08), ge = BitConverter.ToUInt64(e, 0x10);
                    if (ge > gb && ge - gb < 12 * 64 && mem.Read(gb, (int)(ge - gb)) is { } gd)
                        for (var k = 0; k + 12 <= gd.Length; k += 12)
                            goods.Add((BitConverter.ToInt32(gd, k), BitConverter.ToInt32(gd, k + 4)));
                    list.Add(new RouteHistoryEntry(area, route, mem.WString(e, 0x38), (long)BitConverter.ToUInt64(e, 0x28),
                        (int)BitConverter.ToUInt64(e, 0x20), goods));
                }
                node = BitConverter.ToUInt64(n, 0);
            }
        }
        return list;
    }

    private static IEnumerable<ulong> U64s(GameMemory mem, ulong begin, ulong end)
    {
        if (end <= begin || end - begin > 8 * 20000 || (end - begin) % 8 != 0) yield break;
        if (mem.Read(begin, (int)(end - begin)) is not { } d) yield break;
        for (var k = 0; k < d.Length; k += 8) yield return BitConverter.ToUInt64(d, k);
    }

    private async Task<ulong> ExeBaseAsync(CancellationToken ct)
    {
        var reply = await hook.CallAsync("ping", TimeSpan.FromSeconds(10), ct);
        var i = reply.IndexOf("base=", StringComparison.Ordinal);
        if (!reply.StartsWith("ok", StringComparison.Ordinal) || i < 0) throw new InvalidOperationException("Hook-DLL: " + reply);
        return ulong.Parse(reply[(i + 5)..].Split(' ')[0], System.Globalization.NumberStyles.HexNumber);
    }

    /// <summary>Adressen aller Objekte mit Kennung Exe+rva (DLL-Befehl objects → objects.bin).</summary>
    private async Task<List<ulong>> ObjectsAsync(ulong rva, CancellationToken ct)
    {
        var reply = await hook.CallAsync($"objects {rva:x}", TimeSpan.FromSeconds(90), ct);
        if (!reply.StartsWith("ok", StringComparison.Ordinal)) throw new InvalidOperationException("Hook-DLL: " + reply);
        var path = Path.Combine(paths.BridgeDir, "objects.bin");
        using var r = new BinaryReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        if (new string(r.ReadChars(4)) != "AOBJ") throw new InvalidDataException("objects.bin: falsche Kennung");
        var n = r.ReadUInt32();
        var list = new List<ulong>((int)n);
        for (var i = 0; i < n; i++)
        {
            r.ReadUInt64();
            list.Add(r.ReadUInt64());
            r.ReadBytes(20);
        }
        return list;
    }
}
