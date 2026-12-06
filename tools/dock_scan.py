"""Speicherstadt-Verträge im Speicher suchen (nur lesend, niedrige Priorität).

Sucht 4-Byte-ausgerichtete Stellen mit der Export-GUID, in deren Umgebung (±WIN Byte) die Import-GUID steht, und
markiert die Mengen (int32 oder float) in der Umgebung.

Aufruf: python dock_scan.py <export_guid> <import_guid> <export_menge> <import_menge> [--out datei.json]
Beispiel (Testspielstand 06.12.): python dock_scan.py 1010197 120008 20 8
"""
import json
import struct
import sys

import numpy as np

from memread import Reader
from memscan import regions

WIN = 256
CHUNK = 1 << 24


def main():
    exp_g, imp_g, exp_n, imp_n = (int(a) for a in sys.argv[1:5])
    out = sys.argv[sys.argv.index("--out") + 1] if "--out" in sys.argv else None
    marks = {exp_n: "exp_n", imp_n: "imp_n",
             struct.unpack("<I", struct.pack("<f", float(exp_n)))[0]: "exp_f",
             struct.unpack("<I", struct.pack("<f", float(imp_n)))[0]: "imp_f"}
    r = Reader()
    found = []
    scanned = 0
    for rb, rs in regions(r):
        off = 0
        while off < rs:
            n = min(CHUNK + WIN, rs - off)
            try:
                d = r.read(rb + off, n)
            except OSError:
                break
            scanned += len(d)
            a = np.frombuffer(d, dtype=np.uint32, count=len(d) // 4)
            for k in np.nonzero(a == exp_g)[0]:
                k = int(k)
                if k * 4 >= CHUNK and off + CHUNK < rs:
                    continue  # liegt im Überlappungsbereich, kommt im nächsten Block
                lo, hi = max(0, k - WIN // 4), min(len(a), k + WIN // 4)
                w = a[lo:hi]
                imp = [int(i) for i in np.nonzero(w == imp_g)[0]]
                if not imp:
                    continue
                rel = lambda i: (lo + i - k) * 4  # noqa: E731
                mk = [(rel(int(i)), marks[int(w[i])]) for i in range(len(w)) if int(w[i]) in marks]
                found.append({"addr": hex(rb + off + k * 4), "import_at": [rel(i) for i in imp], "marks": mk})
            off += CHUNK
    print(f"{scanned / 2**30:.2f} GiB gelesen, {len(found)} Kandidaten")
    for f in found[:60]:
        print(f["addr"], "Import bei", f["import_at"], "Mengen:", f["marks"][:12])
    if out:
        json.dump(found, open(out, "w"), indent=1)


if __name__ == "__main__":
    main()
