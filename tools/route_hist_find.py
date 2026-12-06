"""Lieferhistorie der Handelsrouten im Speicher finden (nur lesend): Eintrag → Array → Besitzer-Objekt → Kennung.

Aufruf: python route_hist_find.py <Routen-ID> [<Schiffstyp-GUID>]
Eintrag (0x60 Byte, belegt 06.12.): +0x00 ?, +0x08 Trader, +0x10/+0x18/+0x20 vector Waren (je 12 Byte?),
+0x28 u64 Schiffstyp-GUID, +0x30 u64 Zeit (ms), +0x38 i32 Finalized, +0x3C i32 RouteID, +0x40 std::wstring Name
(Puffer/Zeiger 16 Byte, +0x50 Länge, +0x58 Kapazität).
1. sucht per Muster (Schiffstyp, beliebige Zeit, Finalized 1, RouteID) Einträge,
2. bestimmt Anfang/Ende des Arrays,
3. sucht Zeiger auf den Array-Anfang (= vector begin im Besitzer) und gibt die Umgebung mit Exe-Zeigern aus.
"""
import re
import struct
import sys

from find_owner import exe_info
from memread import Reader, lower_own_priority
from memscan import regions

E = 0x60


def find_pattern(r, rx, limit=10, chunk=1 << 24):
    hits = []
    for base, size in regions(r):
        off = 0
        while off < size:
            n = min(chunk, size - off)
            try:
                data = r.read(base + off, n)
            except OSError:
                break
            for m in rx.finditer(data):
                if m.start() % 8 == 0:
                    hits.append(base + off + m.start())
                    if len(hits) >= limit:
                        return hits
            off += n
    return hits


def valid(r, a, rid=None):
    try:
        d = r.read(a, E)
    except OSError:
        return False
    beg, end, cap, ship, t = struct.unpack_from("<QQQQQ", d, 0x10)
    fin, route = struct.unpack_from("<ii", d, 0x38)
    ln, cp = struct.unpack_from("<QQ", d, 0x50)
    return (fin in (0, 1) and 0 < route < 100000 and 0 < t < 10 ** 12 and beg <= end <= cap
            and 0 <= ln <= cp < 1000 and (rid is None or True))


def main():
    lower_own_priority()
    rid = int(sys.argv[1])
    ship = int(sys.argv[2]) if len(sys.argv) > 2 else 1010062
    base, size = exe_info()
    r = Reader()
    rx = re.compile(re.escape(struct.pack("<Q", ship)) + b".{8}" + re.escape(struct.pack("<ii", 1, rid)), re.S)
    hits = find_pattern(r, rx, limit=6)
    print(f"{len(hits)} Muster-Treffer")
    starts = set()
    for h in hits:
        e = h - 0x28
        if not valid(r, e):
            continue
        s = e
        while valid(r, s - E):
            s -= E
        t = e
        while valid(r, t + E):
            t += E
        starts.add((s, (t + E - s) // E))
    for s, n in sorted(starts):
        print(f"Array {s:#x}, {n} Einträge")
        need = struct.pack("<Q", s)
        owners = find_pattern(r, re.compile(re.escape(need), re.S), limit=4)
        for o in owners:
            blk = r.read(o - 0x60, 0xC0)
            print(f"  Zeiger auf Array-Anfang bei {o:#x}:")
            for k in range(0, 0xC0, 8):
                q, = struct.unpack_from("<Q", blk, k)
                tag = f"  Exe+{q - base:#x}" if base <= q < base + size else ""
                lo, hi = struct.unpack_from("<ii", blk, k)
                mark = "  <== begin" if o - 0x60 + k == o else ""
                print(f"    {o - 0x60 + k:#x} (+{k - 0x60:+#x}): {q:#018x} ({lo}, {hi}){tag}{mark}")


if __name__ == "__main__":
    main()
