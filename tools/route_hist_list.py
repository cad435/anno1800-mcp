"""Zeigerliste der Historie-Einträge auslesen und ihren Besitzer suchen (nur lesend).

Aufruf: python route_hist_list.py <adresse_in_der_liste_hex> [--owner]
Historie-Objekt O (Zeiger zeigen auf O; davor 8 Byte Pool-Kopf): O+0x08/+0x10/+0x18 vector Waren (12 Byte je Ware?),
O+0x20 u64 Schiffstyp, O+0x28 u64 Zeit ms, O+0x30 i32 Finalized, O+0x34 i32 RouteID, O+0x38 std::wstring Name
(16 Byte Puffer/Zeiger, +0x48 Länge, +0x50 Kapazität).
"""
import struct
import sys

from find_owner import exe_info
from memread import Reader, lower_own_priority
from npscan import scan_values

sys.stdout.reconfigure(encoding="utf-8")


def entry(r, o):
    try:
        d = r.read(o, 0x58)
    except OSError:
        return None
    beg, end, cap, ship, t = struct.unpack_from("<QQQQQ", d, 0x08)
    fin, rid = struct.unpack_from("<ii", d, 0x30)
    fin &= 0xFF                      # bool, Rest ist Füllmüll
    ln, cp = struct.unpack_from("<QQ", d, 0x48)
    if not (fin in (0, 1) and 0 < rid < 100000 and 0 < t < 10 ** 12 and beg <= end <= cap and 0 < ln <= cp < 500
            and 100000 <= ship < 10 ** 7):
        return None
    if cp > 7:
        sp, = struct.unpack_from("<Q", d, 0x38)
        name = r.read(sp, ln * 2).decode("utf-16-le", "replace")
    else:
        name = d[0x38:0x38 + ln * 2].decode("utf-16-le", "replace")
    goods = []
    if end > beg:
        g = r.read(beg, end - beg)
        step = 12 if (end - beg) % 12 == 0 else 8
        for k in range(0, len(g), step):
            goods.append(struct.unpack_from("<ii", g, k))
    return {"route": rid, "name": name, "t": t, "ship": ship, "fin": fin, "goods": goods, "gbytes": end - beg}


def main():
    lower_own_priority()
    a = int(sys.argv[1], 16) & ~7
    base, size = exe_info()
    r = Reader()
    s = a
    while True:
        p, = struct.unpack("<Q", r.read(s - 8, 8))
        if entry(r, p) is None:
            break
        s -= 8
    e = a
    while True:
        p, = struct.unpack("<Q", r.read(e + 8, 8))
        if entry(r, p) is None:
            break
        e += 8
    n = (e - s) // 8 + 1
    print(f"Liste {s:#x}..{e:#x}: {n} Einträge; davor {r.read(s - 16, 16).hex(' ')}; danach {r.read(e + 8, 16).hex(' ')}")
    for k in range(n):
        p, = struct.unpack("<Q", r.read(s + 8 * k, 8))
        x = entry(r, p)
        print(f"  [{k:3d}] {p:#x} Route {x['route']:3d} {x['name'][:26]:26s} t={x['t'] / 60000:9.1f} min Schiff {x['ship']} "
              f"Waren({x['gbytes']} B) {x['goods'][:4]}")
    if "--owner" in sys.argv:
        hits = scan_values(r, [s, e + 8])
        for addr, val in hits:
            blk = r.read(addr - 0x40, 0x80)
            print(f"== Zeiger auf {'Anfang' if val == s else 'Ende'} bei {addr:#x}")
            for k in range(0, 0x80, 8):
                q, = struct.unpack_from("<Q", blk, k)
                ad = addr - 0x40 + k
                lo, hi = struct.unpack_from("<ii", blk, k)
                tag = f" Exe+{q - base:#x}" if base <= q < base + size else ""
                print(f"   {ad:#x}: {q:#018x} ({lo}, {hi}){tag}{'  <==' if ad == addr else ''}")


if __name__ == "__main__":
    main()
