"""Klassen im Exe-Abbild per RTTI-Namen finden und ihre vtable-RVAs ausgeben (nur lesend, MSVC x64).

Aufruf: python rtti_find.py <Teilstring> [<Teilstring> …]     z. B. python rtti_find.py TradeRoute
Je Treffer: Klassenname, RVA des TypeDescriptors, gefundene vtables (RVA; mehrere bei Mehrfachvererbung, offset
= Lage der Basis im Objekt). Mit der vtable-RVA findet die DLL alle Objekte: pipe_call.py "objects <rva hex>".
"""
import re
import struct
import sys

from find_owner import exe_info
from memread import Reader

sys.stdout.reconfigure(encoding="utf-8")


def read_image(r, base, size, chunk=1 << 22):
    buf = bytearray(size)
    for off in range(0, size, chunk):
        n = min(chunk, size - off)
        try:
            buf[off:off + n] = r.read(base + off, n)
        except OSError:
            for p in range(off, off + n, 0x1000):   # seitenweise; nicht lesbare Seiten bleiben 0
                try:
                    buf[p:p + 0x1000] = r.read(base + p, min(0x1000, off + n - p))
                except OSError:
                    pass
    return bytes(buf)


def main():
    pats = [p.encode() for p in sys.argv[1:]]
    base, size = exe_info()
    r = Reader()
    img = read_image(r, base, size)
    print(f"Exe {base:#x}, {size / 1e6:.0f} MB gelesen")
    for m in re.finditer(rb"\.\?AV[A-Za-z0-9_@?$<>]{3,200}@@", img):
        name = m.group(0)
        if not any(p in name for p in pats):
            continue
        td = m.start() - 0x10                     # TypeDescriptor: pVFTable, spare, name
        cols = []
        for c in re.finditer(re.escape(struct.pack("<I", td)), img):
            col = c.start() - 0x0C
            if col < 0 or col % 4:
                continue
            sig, offset, cd, tdr, cdr, self_rva = struct.unpack_from("<IIIIII", img, col)
            if sig == 1 and tdr == td and self_rva == col:
                cols.append((col, offset))
        vts = []
        for col, offset in cols:
            for p in re.finditer(re.escape(struct.pack("<Q", base + col)), img):
                if p.start() % 8 == 0:
                    vts.append((p.start() + 8, offset))
        print(f"{name.decode(errors='replace')}  TD Exe+{td:#x}  vtables: "
              + (", ".join(f"Exe+{v:#x} (Basis +{o:#x})" for v, o in vts) or "-"))


if __name__ == "__main__":
    main()
