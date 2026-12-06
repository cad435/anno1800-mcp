"""Vorher-Nachher-Suche für Speicherstadt-Verträge (nur lesend, niedrige Priorität).

1) python dock_diff.py mark <guid> <wert> <datei.json>
   merkt alle Stellen, an denen nahe (±RADIUS Byte) einer GUID-Fundstelle der Wert als int32 oder float32 steht.
2) Wert im Spiel ändern.
3) python dock_diff.py check <neuer_wert> <datei.json>
   liest genau diese Stellen erneut und meldet die, die jetzt den neuen Wert enthalten.
"""
import json
import struct
import sys

import numpy as np

from memread import Reader
from memscan import regions

RADIUS = 128
CHUNK = 1 << 24


def as_f(v):
    return struct.unpack("<I", struct.pack("<f", float(v)))[0]


def mark(guid, value, path):
    r = Reader()
    hits = []
    for rb, rs in regions(r):
        off = 0
        while off < rs:
            n = min(CHUNK + RADIUS, rs - off)
            try:
                d = r.read(rb + off, n)
            except OSError:
                break
            a = np.frombuffer(d, dtype=np.uint32, count=len(d) // 4)
            for k in np.nonzero(a == guid)[0]:
                k = int(k)
                if k * 4 >= CHUNK and off + CHUNK < rs:
                    continue
                lo, hi = max(0, k - RADIUS // 4), min(len(a), k + RADIUS // 4)
                for i in range(lo, hi):
                    v = int(a[i])
                    if v == value or v == as_f(value):
                        hits.append({"addr": rb + off + i * 4, "guid_at": (k - i) * 4, "float": v != value})
            off += CHUNK
    json.dump(hits, open(path, "w"))
    print(f"{len(hits)} Stellen gemerkt (GUID {guid}, Wert {value})")


def check(value, path):
    r = Reader()
    hits = json.load(open(path))
    good = []
    for h in hits:
        try:
            v = struct.unpack("<I", r.read(h["addr"], 4))[0]
        except OSError:
            continue
        want = as_f(value) if h["float"] else value
        if v == want:
            good.append(h)
    print(f"{len(good)} von {len(hits)} Stellen haben jetzt {value}")
    for g in good[:40]:
        print(f"  {g['addr']:#x}  ({'float' if g['float'] else 'int'}, GUID bei {g['guid_at']:+d} Byte)")


if __name__ == "__main__":
    if sys.argv[1] == "mark":
        mark(int(sys.argv[2]), int(sys.argv[3]), sys.argv[4])
    else:
        check(int(sys.argv[2]), sys.argv[3])
