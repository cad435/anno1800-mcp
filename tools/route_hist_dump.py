"""Umgebung frischer Historie-Einträge im Speicher ausgeben (nur lesend).

Aufruf: python route_hist_dump.py <Routen-ID> [<Schiffstyp-GUID>=1010062] [<Treffer>=2] [<vorher_hex>=0x100] [<nachher_hex>=0x180]
"""
import re
import struct
import sys

from find_owner import exe_info
from memread import Reader, lower_own_priority
from route_hist_find import find_pattern


def main():
    lower_own_priority()
    rid = int(sys.argv[1])
    ship = int(sys.argv[2]) if len(sys.argv) > 2 else 1010062
    n = int(sys.argv[3]) if len(sys.argv) > 3 else 2
    before = int(sys.argv[4], 16) if len(sys.argv) > 4 else 0x100
    after = int(sys.argv[5], 16) if len(sys.argv) > 5 else 0x180
    base, size = exe_info()
    r = Reader()
    rx = re.compile(re.escape(struct.pack("<Q", ship)) + b".{8}" + re.escape(struct.pack("<ii", 1, rid)), re.S)
    for h in find_pattern(r, rx, limit=n):
        e = h - 0x28
        print(f"===== Eintrag bei {e:#x} (Muster {h:#x})")
        blk = r.read(e - before, before + after)
        for k in range(0, before + after, 8):
            q, = struct.unpack_from("<Q", blk, k)
            lo, hi = struct.unpack_from("<ii", blk, k)
            a = e - before + k
            tag = f" Exe+{q - base:#x}" if base <= q < base + size else ""
            txt = ""
            raw = blk[k:k + 8]
            if all(32 <= raw[i] < 127 and raw[i + 1] == 0 for i in range(0, 8, 2)):
                txt = " '" + raw.decode("utf-16-le") + "'"
            mark = "  <== Eintrag" if a == e else ""
            print(f"  {a:#x} ({a - e:+#06x}): {q:#018x} ({lo}, {hi}){tag}{txt}{mark}")


if __name__ == "__main__":
    main()
