"""Sucht einen u32-Wert im Speicher und meldet Folgen mit gleichem Abstand (Hinweis auf ein Raster/Array). Nur lesend.

Aufruf: python find_runs.py <wert> [min_lauf]
"""
import collections
import struct
import sys

from memread import Reader
from memscan import regions


def main():
    value = int(sys.argv[1])
    min_run = int(sys.argv[2]) if len(sys.argv) > 2 else 6
    needle = struct.pack("<I", value)
    r = Reader()
    addrs, scanned = [], 0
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
                if i % 4 == 0:
                    addrs.append(rb + off + i)
                i = data.find(needle, i + 4)
            off += n
    print(f"{scanned / 1e9:.1f} GB, {len(addrs)} Fundstellen")
    runs, strides = [], collections.Counter()
    start = 0
    for k in range(1, len(addrs) + 1):
        if k < len(addrs) and k - start >= 1:
            s = addrs[k] - addrs[k - 1]
            s0 = addrs[start + 1] - addrs[start] if k - start >= 2 else s
            if s == s0 and s <= 4096:
                continue
        if k - start >= min_run:
            stride = addrs[start + 1] - addrs[start]
            runs.append((k - start, stride, addrs[start]))
            strides[stride] += k - start
        start = k
    print("Abstände (Summe der Lauflängen):", strides.most_common(10))
    for length, stride, a in sorted(runs, reverse=True)[:15]:
        print(f"  Lauf {length:4d} x Abstand {stride:5d} ab 0x{a:x}")


if __name__ == "__main__":
    main()
