"""Prototyp RDA-Leser (Anno 1800, Resource File V2.2) – nur lesend, zum Prüfen des Formats vor der C#-Umsetzung.

Aufruf: python rda_probe.py <archiv.rda> [<suchmuster>]
"""
import struct
import sys
import zlib

MAGIC = b"Resource File V2.2"


def read_blocks(path):
    with open(path, "rb") as f:
        head = f.read(792)
        assert head[:18] == MAGIC, head[:20]
        offset, = struct.unpack_from("<Q", head, 784)
        size = f.seek(0, 2)
        while offset and offset < size:
            f.seek(offset)
            flags, count, dir_comp, dir_size, nxt = struct.unpack("<IIQQQ", f.read(32))
            yield f, offset, flags, count, dir_comp, dir_size
            offset = nxt


def entries(path):
    for f, offset, flags, count, dir_comp, dir_size in read_blocks(path):
        resident = bool(flags & 4)
        # speicherresident: [Blob][Verzeichnis][u64 Blob komprimiert, u64 entpackt][Blockkopf], Offsets ab Blob-Anfang
        f.seek(offset - dir_comp - (16 if resident else 0))
        raw = f.read(dir_comp)
        if flags & 2:
            raise SystemExit(f"verschlüsselter Block bei {offset} – nicht unterstützt")
        if flags & 1:
            raw = zlib.decompress(raw)
        assert len(raw) == count * 560, (len(raw), count)
        mr = None
        if resident:
            f.seek(offset - 16)
            mr_comp, mr_size = struct.unpack("<QQ", f.read(16))
            mr = (offset - 16 - dir_comp - mr_comp, mr_comp, mr_size)
        for k in range(count):
            e = raw[k * 560:(k + 1) * 560]
            # Name endet am ersten UTF-16-Nullzeichen; dahinter kann Müll stehen
            end = next((i for i in range(0, 520, 2) if e[i] == 0 and e[i + 1] == 0), 520)
            name = e[:end].decode("utf-16-le", errors="replace")
            off, comp, usize, ts, _ = struct.unpack_from("<QQQQQ", e, 520)
            if mr and not flags & 1:
                yield {"name": name, "offset": mr[0] + off, "comp": usize, "size": usize, "flags": flags & ~4, "mr": mr}
            else:
                yield {"name": name, "offset": off, "comp": comp, "size": usize, "flags": flags, "mr": mr}


def main():
    path = sys.argv[1]
    pat = sys.argv[2] if len(sys.argv) > 2 else None
    n = 0
    flags_seen = {}
    hits = []
    for e in entries(path):
        n += 1
        flags_seen[e["flags"]] = flags_seen.get(e["flags"], 0) + 1
        if pat and pat in e["name"]:
            hits.append(e)
    print(f"{path}: {n} Dateien, Blockflags {flags_seen}")
    for e in hits[:15]:
        print("  ", e["name"], e["comp"], e["size"], "flags", e["flags"])
    print(f"   … {len(hits)} Treffer für {pat!r}" if pat else "")


if __name__ == "__main__":
    main()
