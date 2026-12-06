"""Routen-Konfiguration im Speicher finden (nur lesend): über die Schiffsliste einer Route (u64 Meta-IDs, aus dem
Spielstand bekannt) → Puffer → Zeiger darauf (vector begin im Routen-Objekt) → Umgebung mit Kennung und Routen-ID.

Aufruf: python route_cfg_find.py <Routen-ID> <Meta-ID> [<Meta-ID> …]
"""
import re
import struct
import sys

from find_owner import exe_info
from memread import Reader, lower_own_priority
from npscan import scan_values
from route_hist_find import find_pattern

sys.stdout.reconfigure(encoding="utf-8")


def main():
    lower_own_priority()
    rid = int(sys.argv[1])
    ids = [int(a) for a in sys.argv[2:]]
    base, size = exe_info()
    r = Reader()
    pat = b"".join(struct.pack("<Q", i) for i in ids)
    bufs = find_pattern(r, re.compile(re.escape(pat), re.S), limit=8)
    print("Puffer:", [hex(b) for b in bufs])
    hits = scan_values(r, bufs)
    for addr, val in hits:
        blk = r.read(addr - 0xC0, 0x180)
        print(f"== Zeiger auf Puffer {val:#x} bei {addr:#x}")
        for k in range(0, 0x180, 8):
            q, = struct.unpack_from("<Q", blk, k)
            lo, hi = struct.unpack_from("<ii", blk, k)
            ad = addr - 0xC0 + k
            tag = f" Exe+{q - base:#x}" if base <= q < base + size else ""
            raw = blk[k:k + 8]
            txt = " '" + raw.decode("utf-16-le") + "'" if all(32 <= raw[i] < 127 and raw[i + 1] == 0 for i in range(0, 8, 2)) else ""
            mark = "  <==" if ad == addr else (f"  <- {rid}?" if rid in (lo, hi) else "")
            print(f"   {ad:#x} ({ad - addr:+#06x}): {q:#018x} ({lo}, {hi}){tag}{txt}{mark}")


if __name__ == "__main__":
    main()
