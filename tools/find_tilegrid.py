"""Sucht ein Belegungsraster: dieselbe Objekt-ID 3x hintereinander (u16 oder u32) und dieselbe Folge in
den nächsten Zeilen mit festem Abstand (= Zeilenbreite). Nur lesend.

Aufruf: python find_tilegrid.py <objectId> [<objectId2> ...] [--run N]   (N gleiche Werte am Stück, Standard 3)
"""
import struct
import sys

from memread import Reader
from memscan import regions


def scan(r, patterns):
    hits = {k: [] for k in patterns}
    for rb, size in regions(r):
        off = 0
        while off < size:
            n = min(1 << 24, size - off)
            try:
                data = r.read(rb + off, n)
            except OSError:
                break
            for key, pat in patterns.items():
                i = data.find(pat)
                while i != -1:
                    hits[key].append((rb + off + i, data, i))
                    if len(hits[key]) > 2000:
                        break
                    i = data.find(pat, i + 1)
            off += n
    return hits


def main():
    r = Reader()
    args = sys.argv[1:]
    run = 3
    if "--run" in args:
        k = args.index("--run")
        run = int(args[k + 1])
        del args[k:k + 2]
    for obj in map(int, args):
        patterns = {"u16": struct.pack("<H", obj) * run, "u32": struct.pack("<I", obj) * run}
        hits = scan(r, patterns)
        for key, lst in hits.items():
            addrs = sorted(a for a, _, _ in lst)
            deltas = {}
            for a in addrs:
                for b in addrs:
                    d = b - a
                    if 0 < d <= 1 << 16:
                        deltas[d] = deltas.get(d, 0) + 1
            best = sorted(deltas.items(), key=lambda kv: -kv[1])[:5]
            print(f"obj {obj} {key}: {len(addrs)} Treffer; häufigste Abstände: {best}")
            for a in addrs[:6]:
                print(f"    0x{a:x}")


if __name__ == "__main__":
    main()
