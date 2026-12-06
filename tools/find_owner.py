"""Findet Besitzerobjekte einer Datenstruktur (nur lesend):
Zeiger in den Bereich [ziel-spanne, ziel+spanne] suchen, dann rückwärts nach einem vtable-Zeiger (Wert im Exe-Image)
suchen = Objektanfang. Zur vtable den RTTI-Typnamen lesen (vtable[-1] -> CompleteObjectLocator -> TypeDescriptor).

Aufruf: python find_owner.py <ziel_hex> [spanne_hex] [max_treffer]
"""
import struct
import sys

from memread import Reader
from memscan import regions
from pipe_call import call


def exe_info():
    reply = call("ping")
    base = int(reply.split("base=")[1].split()[0], 16)
    size = int(reply.split("size=")[1].split()[0])
    return base, size


def rtti_name(r, base, size, vtable):
    """MSVC x64: vtable[-1] = COL; COL+0x0C = RVA TypeDescriptor; TD+0x10 = Name."""
    try:
        col, = struct.unpack("<Q", r.read(vtable - 8, 8))
        if not base <= col < base + size:
            return None
        td_rva, = struct.unpack("<I", r.read(col + 0x0C, 4))
        name = r.read(base + td_rva + 0x10, 64).split(b"\0")[0]
        return name.decode(errors="replace")
    except OSError:
        return None


def main():
    target = int(sys.argv[1], 16)
    span = int(sys.argv[2], 16) if len(sys.argv) > 2 else 0x1000
    limit = int(sys.argv[3]) if len(sys.argv) > 3 else 40
    base, size = exe_info()
    r = Reader()
    lo, hi = target - span, target + span
    hits = []
    for rb, rs in regions(r):
        off = 0
        while off < rs:
            n = min(1 << 24, rs - off)
            try:
                d = r.read(rb + off, n)
            except OSError:
                break
            mv = memoryview(d).cast("Q") if len(d) % 8 == 0 else None
            if mv is not None:
                for k in range(len(mv)):
                    v = mv[k]
                    if lo <= v <= hi:
                        hits.append((rb + off + k * 8, v))
            off += n
    print(f"{len(hits)} Zeiger in den Bereich 0x{lo:x}..0x{hi:x}")
    for a, v in hits[:limit]:
        # rückwärts (max. 0x400) nach vtable suchen
        found = None
        try:
            back = r.read(a - 0x400, 0x408)
            for k in range(0x400, -1, -8):
                q, = struct.unpack_from("<Q", back, k)
                if base <= q < base + size and q % 8 == 0:
                    name = rtti_name(r, base, size, q)
                    if name:
                        found = (a - 0x400 + k, q, name)
                        break
        except OSError:
            pass
        if found:
            obj, vt, name = found
            print(f"  0x{a:x} -> 0x{v:x} (Ziel{v - target:+#x})  Objekt 0x{obj:x} Feld +0x{a - obj:x}  vtable Exe+0x{vt - base:x} {name}")
        else:
            print(f"  0x{a:x} -> 0x{v:x} (Ziel{v - target:+#x})  kein Objektanfang gefunden")


if __name__ == "__main__":
    main()
