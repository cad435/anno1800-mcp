"""Sucht Objekte mit einer bestimmten GUID bei +0x08 und OID (+0x28) einer Area – unabhängig von der vtable (nur lesend).

Aufruf: python find_guid_objects.py <guid> <areaId> [max]
"""
import collections
import struct
import sys

from memread import Reader
from memscan import regions


def main():
    guid, aid = int(sys.argv[1]), int(sys.argv[2])
    limit = int(sys.argv[3]) if len(sys.argv) > 3 else 20
    needle = struct.pack("<I", guid)
    r = Reader()
    hits, vtables, scanned = [], collections.Counter(), 0
    for rb, size in regions(r):
        off = 0
        while off < size:
            n = min(1 << 24, size - off)
            try:
                data = r.read(rb + off, n)
            except OSError:
                break
            scanned += len(data)
            i = data.find(needle)
            while i != -1:
                b = i - 8
                if b >= 0 and b % 8 == 0 and b + 0x50 <= len(data):
                    oid, = struct.unpack_from("<Q", data, b + 0x28)
                    if (oid >> 32) & 0xFFFF == aid:
                        vt, = struct.unpack_from("<Q", data, b)
                        x, y, z, rot = struct.unpack_from("<4f", data, b + 0x40)
                        vtables[vt] += 1
                        if len(hits) < limit:
                            hits.append((rb + off + b, vt, oid & 0xFFFFFFFF, x, y, z, rot))
                i = data.find(needle, i + 1)
            off += n
    print(f"{scanned / 1e9:.1f} GB, Treffer je vtable: {[(hex(v), c) for v, c in vtables.most_common(5)]}")
    for h in hits:
        print(f"  0x{h[0]:x} vt=0x{h[1]:x} obj={h[2]} x={h[3]:.2f} y={h[4]:.2f} z={h[5]:.2f} rot={h[6]:.3f}")


if __name__ == "__main__":
    main()
