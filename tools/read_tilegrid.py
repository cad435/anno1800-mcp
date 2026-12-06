"""Liest das Tile-Raster (1 Byte/Tile, 16x16-Blöcke) über die Block-Zeigertabelle (128 Zeiger/Zeile) aus
und kalibriert den Versatz Tabelle -> Kartenblock gegen die Gebäudeflächen aus dem Objekt-Schnappschuss.

Aufruf: python read_tilegrid.py <ptrmap.bin> <ptrmap_base_hex> <world.json> <areaId> <out.json> [rows]
Ergebnis: {"x0","z0","w","h","tiles":[[...]]} in Spiel-Tile-Koordinaten (x = x0 + Spalte, z = z0 + Zeile).
"""
import json
import struct
import sys

from fit_chunks import occupancy
from memread import Reader

STREET = {0x0A, 0x0B}


def main():
    ptr_path, base_hex, world, aid, out = sys.argv[1:6]
    max_rows = int(sys.argv[6]) if len(sys.argv) > 6 else 64
    d = open(ptr_path, "rb").read()
    q = struct.unpack(f"<{len(d) // 8}Q", d)
    r = Reader()
    chunks = {}  # (col,row) -> 256 Bytes
    for i, v in enumerate(q[: 128 * max_rows]):
        if (v >> 40) != 0x2 or (v >> 32) < 0x200:  # nur plausible Heap-Zeiger
            continue
        try:
            t = r.read(v, 256)
        except OSError:
            continue
        chunks[(i % 128, i // 128)] = t
    occ = occupancy(world, int(aid))
    # Versatz (dx, dz) so wählen, dass belegte Nicht-Straßen-Tiles mit Gebäudeflächen übereinstimmen
    best = (-10 ** 9, None)
    for dx in range(-48, -16):
        for dz in range(30, 56):
            score = 0
            for (col, row), t in chunks.items():
                cx, cz = col + dx, row + dz
                for k in range(0, 256, 3):  # Stichprobe
                    v = t[k]
                    if (cx * 16 + k % 16, cz * 16 + k // 16) in occ:
                        score += 1 if (v and v not in STREET) else -1
            if score > best[0]:
                best = (score, (dx, dz))
    dx, dz = best[1]
    print(f"{len(chunks)} Blöcke gelesen; bester Versatz Spalte{dx:+d}, Zeile{dz:+d} (Score {best[0]})")
    cols = [c for c, _ in chunks]
    rows = [rr for _, rr in chunks]
    x0, z0 = (min(cols) + dx) * 16, (min(rows) + dz) * 16
    W, H = (max(cols) - min(cols) + 1) * 16, (max(rows) - min(rows) + 1) * 16
    grid = [[0] * W for _ in range(H)]
    for (col, row), t in chunks.items():
        bx, bz = (col + dx) * 16 - x0, (row + dz) * 16 - z0
        for k in range(256):
            grid[bz + k // 16][bx + k % 16] = t[k]
    json.dump({"x0": x0, "z0": z0, "w": W, "h": H, "offset": [dx, dz], "tiles": grid}, open(out, "w"))
    hist = {}
    for row in grid:
        for v in row:
            hist[v] = hist.get(v, 0) + 1
    print(f"Raster {W}x{H} ab x={x0}, z={z0}; Werte: " + ", ".join(f"{k:#04x}:{n}" for k, n in sorted(hist.items())))


if __name__ == "__main__":
    main()
