"""Besitzer der Historie-Einträge finden (nur lesend): mehrere frische Einträge suchen, dann in EINEM Durchlauf alle
Zeiger auf Eintrag+0 / +8 / +0x10 sammeln und deren Umgebung (Zeigerlisten) ausgeben.

Aufruf: python route_hist_owner.py <Routen-ID> [<Schiffstyp-GUID>=1010062] [<Einträge>=4]
"""
import re
import struct
import sys

from find_owner import exe_info
from memread import Reader, lower_own_priority
from npscan import scan_values
from route_hist_find import find_pattern


def main():
    lower_own_priority()
    rid = int(sys.argv[1])
    ship = int(sys.argv[2]) if len(sys.argv) > 2 else 1010062
    n = int(sys.argv[3]) if len(sys.argv) > 3 else 4
    base, size = exe_info()
    r = Reader()
    rx = re.compile(re.escape(struct.pack("<Q", ship)) + b".{8}" + re.escape(struct.pack("<ii", 1, rid)), re.S)
    entries = [h - 0x28 for h in find_pattern(r, rx, limit=n)]
    print("Einträge:", [hex(e) for e in entries])
    targets = {}
    for e in entries:
        for d in (0, 8, 0x10):
            targets[e + d] = (e, d)
    hits = scan_values(r, list(targets))
    print(len(hits), "Zeiger gefunden")
    for addr, val in hits[:20]:
        e, d = targets[val]
        blk = r.read(addr - 0x40, 0x80)
        print(f"== Zeiger bei {addr:#x} → Eintrag {e:#x}+{d:#x}")
        for k in range(0, 0x80, 8):
            q, = struct.unpack_from("<Q", blk, k)
            a = addr - 0x40 + k
            tag = f" Exe+{q - base:#x}" if base <= q < base + size else ""
            mark = "  <==" if a == addr else ""
            print(f"   {a:#x}: {q:#018x}{tag}{mark}")


if __name__ == "__main__":
    main()
