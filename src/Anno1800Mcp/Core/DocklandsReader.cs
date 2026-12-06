using System.Buffers.Binary;
using System.Globalization;

namespace Anno1800Mcp.Core;

/// <summary>Ein Speicherstadt-Vertrag: Händler, Export (Ware, Menge) → Kurs → Import (Ware, Menge).</summary>
public sealed record DocklandsContract(int Index, int Trader, int ExportGood, int ExportAmount, float Rate, int ImportGood, int ImportAmount);

/// <summary>Speicherstadt einer Insel mit ihren aktiven Verträgen.</summary>
public sealed record DocklandsState(ulong Address, int AreaId, List<DocklandsContract> Contracts);

/// <summary>
/// Liest Speicherstadt-Verträge über die Hook-DLL (nur lesend; vorhandene Befehle <c>objects</c> und <c>read</c>).
/// Deterministischer Leseweg (06.12., Testspielstand bestätigt, Vorher-Nachher 20→30 Wolle / 8→12 Holz):
/// Objekt mit Kennung Exe+0x5E600A0 an +0x00 (eins je Speicherstadt); +0x44 u32 AreaID; +0x50/+0x58/+0x60 std::vector
/// (Anfang/Ende/Kapazität) von Verträgen à 0x24 Byte: u32 Händler (Text-GUID „ImportTrader_xx_Name“), u32 0,
/// u32 Exportware, u32 Exportmenge, f32 Kurs, u32 Importware, u32 Importmenge, u32 0, u32 ?.
/// Gilt nur für die Exe mit TimeDateStamp 1731334369 (die DLL lehnt andere ab).
/// </summary>
public sealed class DocklandsReader(HookClient hook, AnnoPaths paths, ActivityLog log)
{
    public const ulong MarkerRva = 0x5E600A0;
    private const int ContractSize = 0x24;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<ulong> _objects = [];
    private ulong _exeBase;

    public async Task<List<DocklandsState>> ReadAsync(bool rescan, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_exeBase == 0) _exeBase = await ExeBaseAsync(ct);
            var marker = _exeBase + MarkerRva;
            // Gemerkte Adressen gelten nur, solange die Kennung noch dort steht (Spielstand gewechselt → neu suchen)
            if (rescan || _objects.Count == 0 || !await AllValidAsync(marker, ct)) await ScanAsync(ct);
            var result = new List<DocklandsState>();
            foreach (var addr in _objects)
            {
                var head = await ReadAsync(addr, 0x68, ct);
                if (head is null || BinaryPrimitives.ReadUInt64LittleEndian(head) != marker) continue;
                var area = (int)BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(0x44));
                ulong begin = BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(0x50)),
                      end = BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(0x58)),
                      cap = BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(0x60));
                if (!(begin <= end && end <= cap) || (end - begin) % ContractSize != 0 || end - begin > ContractSize * 64) continue;
                var contracts = new List<DocklandsContract>();
                if (end > begin && await ReadAsync(begin, (int)(end - begin), ct) is { } data)
                    for (var i = 0; i * ContractSize < data.Length; i++)
                    {
                        var s = data.AsSpan(i * ContractSize, ContractSize);
                        contracts.Add(new DocklandsContract(i,
                            (int)BinaryPrimitives.ReadUInt32LittleEndian(s),
                            (int)BinaryPrimitives.ReadUInt32LittleEndian(s[0x08..]),
                            (int)BinaryPrimitives.ReadUInt32LittleEndian(s[0x0C..]),
                            BinaryPrimitives.ReadSingleLittleEndian(s[0x10..]),
                            (int)BinaryPrimitives.ReadUInt32LittleEndian(s[0x14..]),
                            (int)BinaryPrimitives.ReadUInt32LittleEndian(s[0x18..])));
                    }
                result.Add(new DocklandsState(addr, area, contracts));
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ulong> ExeBaseAsync(CancellationToken ct)
    {
        var reply = await hook.CallAsync("ping", TimeSpan.FromSeconds(10), ct);
        var i = reply.IndexOf("base=", StringComparison.Ordinal);
        if (!reply.StartsWith("ok", StringComparison.Ordinal) || i < 0) throw new InvalidOperationException("Hook-DLL: " + reply);
        return ulong.Parse(reply[(i + 5)..].Split(' ')[0], NumberStyles.HexNumber);
    }

    private async Task ScanAsync(CancellationToken ct)
    {
        var reply = await hook.CallAsync($"objects {MarkerRva:x}", TimeSpan.FromSeconds(90), ct);
        if (!reply.StartsWith("ok", StringComparison.Ordinal)) throw new InvalidOperationException("Hook-DLL: " + reply);
        using var r = new BinaryReader(File.OpenRead(Path.Combine(paths.BridgeDir, "objects.bin")));
        if (new string(r.ReadChars(4)) != "AOBJ") throw new InvalidDataException("objects.bin: falsche Kennung");
        var n = r.ReadUInt32();
        var list = new List<ulong>();
        for (var i = 0; i < n; i++)
        {
            r.ReadUInt64();              // OID-Feld (hier bedeutungslos)
            list.Add(r.ReadUInt64());    // Objektadresse
            r.ReadBytes(20);             // GUID/Position (bedeutungslos)
        }
        _objects = list;
        log.Add("Speicherstadt", $"{list.Count} Speicherstadt-Objekt(e) gefunden");
    }

    private async Task<bool> AllValidAsync(ulong marker, CancellationToken ct)
    {
        foreach (var a in _objects)
            if (await ReadAsync(a, 8, ct) is not { } d || BinaryPrimitives.ReadUInt64LittleEndian(d) != marker) return false;
        return true;
    }

    private async Task<byte[]?> ReadAsync(ulong addr, int len, CancellationToken ct)
    {
        var reply = await hook.CallAsync($"read {addr:x} {len}", TimeSpan.FromSeconds(10), ct);
        return reply.StartsWith("ok ", StringComparison.Ordinal) ? Convert.FromHexString(reply[3..].Trim()) : null;
    }
}
