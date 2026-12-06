"""Sucht zu einer OID das Engine-Objekt mit Position (nur lesend).

Aufruf: python find_position.py <OID dezimal oder hex>
Für jede Fundstelle der OID werden mögliche Objektanfänge (Fundstelle - 0x00..0x78) geprüft:
Positionskandidat = float bei Anfang+0x40 und +0x48 (Muster egomeh), plausibel 1..5000.
"""
import struct
import sys

from memread import Reader
from memscan import scan


def plausible(v):
    return 1.0 < v < 5000.0


def main():
    s = sys.argv[1]
    oid = int(s, 16) if s.lower().startswith("0x") else int(s)
    r = Reader()
    hits, total = scan(r, oid, 200)
    print(f"OID 0x{oid:x}: {len(hits)} Fundstellen ({total / 1e9:.1f} GB)")
    seen = {}
    for h in hits:
        for back in range(0, 0x80, 8):
            base = h - back
            try:
                d = r.read(base + 0x40, 16)
            except OSError:
                continue
            x, y1, z, rot = struct.unpack("<4f", d)
            if plausible(x) and plausible(z) and -10 < rot < 10:
                key = (round(x, 2), round(z, 2))
                seen.setdefault(key, []).append((base, back, y1, rot))
    for (x, z), lst in sorted(seen.items(), key=lambda kv: -len(kv[1])):
        offs = sorted({b for _, b, _, _ in lst})
        print(f"x={x:9.2f} z={z:9.2f}  y={lst[0][2]:8.3f} rot={lst[0][3]:7.3f}  {len(lst)}x  OID-Offset im Objekt: {[hex(o) for o in offs]}  z.B. Objekt 0x{lst[0][0]:x}")


if __name__ == "__main__":
    main()
