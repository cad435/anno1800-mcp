"""Speicherstadt-Handelsdaten im Speicher prüfen (nur lesend): vtable-RVA und RTTI des Besitzer-Objekts, dann alle
Objekte mit dieser vtable suchen und ihre Vertrags-vectors ausgeben.

Aufruf: python dock_owner.py <objekt_hex>        (Objekt mit vtable an +0)
"""
import struct
import sys

from find_owner import exe_info, rtti_name
from memread import Reader
from npscan import scan_values

CONTRACT = 0x24


def contracts(r, obj):
    begin, end, cap = struct.unpack("<QQQ", r.read(obj + 0x50, 24))
    if not (begin <= end <= cap) or (end - begin) % CONTRACT or end - begin > CONTRACT * 64:
        return None
    out = []
    data = r.read(begin, end - begin) if end > begin else b""
    for i in range(0, len(data), CONTRACT):
        trader, z, eg, ea, rate, ig, ia, z2, x = struct.unpack("<IIIIfIIII", data[i:i + CONTRACT])
        out.append((trader, eg, ea, round(rate, 4), ig, ia, z, z2, hex(x)))
    return out


def main():
    obj = int(sys.argv[1], 16)
    base, size = exe_info()
    r = Reader()
    vt, = struct.unpack("<Q", r.read(obj, 8))
    print(f"Exe-Basis {base:#x}, vtable {vt:#x} = Exe+{vt - base:#x}, RTTI {rtti_name(r, base, size, vt)}")
    hits = scan_values(r, [vt])
    print(len(hits), "Objekte mit dieser vtable")
    for addr, _ in hits:
        a, area = struct.unpack("<II", r.read(addr + 0x40, 8))
        c = contracts(r, addr)
        print(f"  {addr:#x}  +0x40={a} AreaID={area}  Verträge: {c}")


if __name__ == "__main__":
    main()
