"""Ordnet Tile-Blöcke (16x16, 1 Byte/Tile) der Karte zu, indem belegte Tiles mit Gebäudeflächen
aus dem Objekt-Schnappschuss verglichen werden.

Aufruf: python fit_chunks.py <region.bin> <first_header_offset_hex> <world.json> <areaId>
"""
import json
import os
import math
import sys

PRESETS = os.path.join(os.path.dirname(__file__), "..", "research", "annodesigner", "presets.json")
STREET = {0x0A, 0x0B}


def occupancy(world, aid):
    presets = {b["Guid"]: b for b in json.load(open(PRESETS, encoding="utf-8"))["Buildings"] if b.get("Guid")}
    occ = set()
    for o in json.load(open(world))["objects"]:
        if o["aid"] != aid or o["guid"] not in presets:
            continue
        p = presets[o["guid"]]
        w, h = p["BuildBlocker"]["x"], p["BuildBlocker"]["z"]
        if round(o["rot"] / (math.pi / 2)) % 2:
            w, h = h, w
        x0, z0 = round(o["x"] - w / 2), round(o["z"] - h / 2)
        for x in range(x0, x0 + w):
            for z in range(z0, z0 + h):
                occ.add((x, z))
    return occ


TRANSFORMS = {  # (r, c) im Block -> (dx, dz)
    "x=c,z=r": lambda r, c: (c, r), "x=r,z=c": lambda r, c: (r, c),
    "x=15-c,z=r": lambda r, c: (15 - c, r), "x=c,z=15-r": lambda r, c: (c, 15 - r),
    "x=15-r,z=c": lambda r, c: (15 - r, c), "x=r,z=15-c": lambda r, c: (r, 15 - c),
    "x=15-c,z=15-r": lambda r, c: (15 - c, 15 - r), "x=15-r,z=15-c": lambda r, c: (15 - r, 15 - c),
}


def main():
    data = open(sys.argv[1], "rb").read()
    first = int(sys.argv[2], 16)
    occ = occupancy(sys.argv[3], int(sys.argv[4]))
    xs = [x for x, _ in occ]
    zs = [z for _, z in occ]
    cx_range = range(min(xs) // 16 - 2, max(xs) // 16 + 3)
    cz_range = range(min(zs) // 16 - 2, max(zs) // 16 + 3)
    recs = []
    o = first
    while o + 272 <= len(data):
        head, tiles = data[o:o + 16], data[o + 16:o + 272]
        recs.append((head[13] | head[14] << 8, tiles))
        o += 272
    dense = sorted(recs, key=lambda r: -sum(1 for t in r[1] if t and t not in STREET))[:12]
    for cid, tiles in dense:
        bld = [(i // 16, i % 16) for i, t in enumerate(tiles) if t and t not in STREET]
        free = [(i // 16, i % 16) for i, t in enumerate(tiles) if not t]
        best = (-1, None)
        for tname, tf in TRANSFORMS.items():
            for cx in cx_range:
                for cz in cz_range:
                    hit = sum(1 for r, c in bld if (cx * 16 + tf(r, c)[0], cz * 16 + tf(r, c)[1]) in occ)
                    miss = sum(1 for r, c in free if (cx * 16 + tf(r, c)[0], cz * 16 + tf(r, c)[1]) in occ)
                    score = hit - 2 * miss
                    if score > best[0]:
                        best = (score, (tname, cx, cz, hit, len(bld), miss))
        tname, cx, cz, hit, nb, miss = best[1]
        print(f"Block {cid:4d}: bester Fit {tname}  cx={cx} cz={cz}  Treffer {hit}/{nb}, Fehltreffer frei {miss}")


if __name__ == "__main__":
    main()
