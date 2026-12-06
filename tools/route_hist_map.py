"""Historie einer Insel als Hash-Map RouteID → vector<Eintrag*> ablaufen (nur lesend).

Aufruf: python route_hist_map.py <knoten_hex> [--owner]
Knoten (std::unordered_map, MSVC-Liste): +0x00 next, +0x08 prev, +0x10 i32 RouteID, +0x18/+0x20/+0x28 vector<Eintrag*>.
Läuft next bis zum Ausgangsknoten zurück; der Knoten ohne gültigen Schlüssel/vector ist der Listenkopf (gehört dem Besitzer).
"""
import struct
import sys

from find_owner import exe_info
from memread import Reader, lower_own_priority
from npscan import scan_values
from route_hist_list import entry

sys.stdout.reconfigure(encoding="utf-8")


def main():
    lower_own_priority()
    start = int(sys.argv[1], 16)
    base, size = exe_info()
    r = Reader()
    node, seen, head = start, set(), None
    rows = []
    while node not in seen and len(seen) < 2000:
        seen.add(node)
        nxt, prv, key = struct.unpack("<QQi", r.read(node, 20))
        beg, end, cap = struct.unpack("<QQQ", r.read(node + 0x18, 24))
        ok = 0 < key < 100000 and beg <= end <= cap and (end - beg) % 8 == 0 and end - beg < 8 * 5000
        if ok and end > beg:
            p, = struct.unpack("<Q", r.read(beg, 8))
            ok = entry(r, p) is not None
        if not ok:
            head = node
            rows.append((node, None, 0, None))
        else:
            n = (end - beg) // 8
            last = entry(r, struct.unpack("<Q", r.read(end - 8, 8))[0]) if n else None
            rows.append((node, key, n, last))
        node = nxt
    for node, key, n, last in rows:
        if key is None:
            print(f"  {node:#x}: KOPF (kein Eintrag)")
        else:
            print(f"  {node:#x}: Route {key:3d}  {n:3d} Einträge  {last['name'] if last else ''}  letzter t={last['t'] / 60000 if last else 0:.1f} min")
    print(len(rows), "Knoten; Kopf:", hex(head) if head else "-")
    if head and "--owner" in sys.argv:
        for addr, val in scan_values(r, [head]):
            blk = r.read(addr - 0x60, 0xC0)
            print(f"== Zeiger auf Kopf bei {addr:#x}")
            for k in range(0, 0xC0, 8):
                q, = struct.unpack_from("<Q", blk, k)
                ad = addr - 0x60 + k
                lo, hi = struct.unpack_from("<ii", blk, k)
                tag = f" Exe+{q - base:#x}" if base <= q < base + size else ""
                print(f"   {ad:#x}: {q:#018x} ({lo}, {hi}){tag}{'  <==' if ad == addr else ''}")


if __name__ == "__main__":
    main()
