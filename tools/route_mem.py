"""Handelsrouten im Speicher von Anno1800.exe finden (nur lesend) – Vorarbeit für den Live-Weg über die DLL.

Aufruf: python route_mem.py "<Routenname>" [<Routen-ID>]
1. sucht den Routennamen als UTF-16 im beschreibbaren Privatspeicher,
2. sucht 8-Byte-Zeiger auf jeden Fund (Zeichenkette liegt meist im Heap, das Objekt hält einen Zeiger),
3. gibt die Umgebung der Zeiger aus (±0x80 Byte) und markiert dort die Routen-ID.
"""
import struct
import sys

from memread import Reader, lower_own_priority
from memscan import regions


def find_bytes(r, needle, limit=20, chunk=1 << 24, align=2):
    hits = []
    for base, size in regions(r):
        off = 0
        while off < size:
            n = min(chunk, size - off)
            try:
                data = r.read(base + off, n + len(needle))
            except OSError:
                try:
                    data = r.read(base + off, n)
                except OSError:
                    break
            i = data.find(needle)
            while i != -1:
                if i % align == 0:
                    hits.append(base + off + i)
                    if len(hits) >= limit:
                        return hits
                i = data.find(needle, i + 1)
            off += n
    return hits


def main():
    lower_own_priority()
    name = sys.argv[1]
    rid = int(sys.argv[2]) if len(sys.argv) > 2 else None
    r = Reader()
    strs = find_bytes(r, name.encode("utf-16-le"))
    print(f"{len(strs)} Fundstellen des Namens")
    for s in strs[:8]:
        print(f"  Text bei 0x{s:x}")
        ptrs = find_bytes(r, struct.pack("<Q", s), limit=6, align=8)
        for p in ptrs:
            base = p - 0x80
            data = r.read(base, 0x100)
            print(f"    Zeiger bei 0x{p:x}:")
            for o in range(0, 0x100, 16):
                row = data[o:o + 16]
                ints = struct.unpack("<4i", row)
                mark = "  <- ID?" if rid is not None and rid in ints else ""
                here = "  <== Zeiger" if base + o <= p < base + o + 16 else ""
                print(f"      {base + o:#x}: {row.hex(' ')}  {ints}{mark}{here}")


if __name__ == "__main__":
    main()
