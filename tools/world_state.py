"""Deterministischer Leseweg für Straßenraster und Schienen aller Sessions (nur lesend, Python-Referenz für die DLL).

Grundlage (docs/Hook_Konzept.md, Exe-TimeDateStamp 1731334369):
  OMT (vtable Exe+0x5072B88), eine Instanz pro Session:
    +0x30 -> OOC (vtable Exe+0x5070C00): +0x08 u32 Session-GUID, +0x0C u16 Session-ID
    +0x98 -> Rasterdeskriptor: u32 Breite, u32 Blöcke/Zeile, u32 Höhe, u32 0, vector<uint8_t(*)[256]> (Anfang/Ende/Kap.)
  ONX (vtable Exe+0x5070C50), eine Instanz pro Area: +0x08 u16 AreaID, +0x108 -> QQU (vtable Exe+0x50D24D0)
    QQU +0x70 Anfang / +0x80 Ende eines Arrays aus 24-Byte-Slots:
    int32 x, int32 z, int16 x, int16 z, u16 0xFFFF, u16 0xFF7F, u32 0, u32 Flags (unbelegt = 0)

Aufruf: python world_state.py [ausgabe_ordner]
  -> grid_s<id>.npy (uint8[Höhe, Breite], Index [z, x]) + state.json (Sessions, Schienen je Area)
"""
import json
import os
import struct
import sys
import time

import numpy as np

from find_owner import exe_info
from memread import Reader, lower_own_priority
from npscan import scan_values

VT_OMT = 0x5072B88
VT_OOC = 0x5070C00
VT_ONX = 0x5070C50
VT_QQU = 0x50D24D0
RAIL_MARK = (0xFFFF, 0xFF7F)


def q(r, addr):
    return struct.unpack("<Q", r.read(addr, 8))[0]


def read_session_grid(r, base, omt):
    """Liefert (Session-ID, GUID, Raster) oder wirft ValueError, wenn eine Prüfung fehlschlägt."""
    if q(r, omt) != base + VT_OMT:
        raise ValueError("OMT-vtable passt nicht")
    ooc = q(r, omt + 0x30)
    if q(r, ooc) != base + VT_OOC:
        raise ValueError("OOC-vtable passt nicht")
    guid, sid = struct.unpack("<IH", r.read(ooc + 0x08, 6))
    desc = q(r, omt + 0x98)
    w, cpr, h, _, b, e, c = struct.unpack("<IIIIQQQ", r.read(desc, 0x28))
    if not (w == cpr * 16 and h % 16 == 0 and b <= e <= c and (e - b) // 8 == cpr * (h // 16)):
        raise ValueError(f"Deskriptor inkonsistent: {w}x{h}, {cpr}/Zeile, {(e - b) // 8} Einträge")
    table = np.frombuffer(r.read(b, e - b), dtype=np.uint64)
    grid = np.zeros((h, w), dtype=np.uint8)
    for i in np.nonzero(table)[0]:
        bz, bx = divmod(int(i), cpr)
        grid[bz * 16:bz * 16 + 16, bx * 16:bx * 16 + 16] = np.frombuffer(r.read(int(table[i]), 256), dtype=np.uint8).reshape(16, 16)
    return sid, guid, grid


def read_area_rails(r, base, onx):
    """Liefert (AreaID, [(x, z, flags), …]) oder None, wenn die Area keine Schienenmenge hat."""
    if q(r, onx) != base + VT_ONX:
        return None
    aid, = struct.unpack("<H", r.read(onx + 0x08, 2))
    qqu = q(r, onx + 0x108)
    try:
        if q(r, qqu) != base + VT_QQU:
            return None
        b, _, e = struct.unpack("<QQQ", r.read(qqu + 0x70, 24))
    except OSError:
        return None
    if not b or e <= b or (e - b) % 24:
        return aid, []
    data = r.read(b, e - b)
    rails = []
    for k in range(0, len(data), 24):
        x, z, sx, sz, m1, m2, _, flags = struct.unpack_from("<iihhHHII", data, k)
        if (m1, m2) == RAIL_MARK and sx == x and sz == z:
            rails.append((x, z, flags))
    return aid, rails


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "..", "research", "state")
    os.makedirs(out, exist_ok=True)
    lower_own_priority()
    base, size = exe_info()
    r = Reader()
    t0 = time.time()
    hits = scan_values(r, [base + VT_OMT, base + VT_ONX])
    print(f"vtable-Scan: {len(hits)} Treffer in {time.time() - t0:.0f} s")
    sessions, rails = {}, {}
    for addr, vt in hits:
        try:
            if vt == base + VT_OMT:
                sid, guid, grid = read_session_grid(r, base, addr)
                np.save(os.path.join(out, f"grid_s{sid}.npy"), grid)
                streets = int(np.isin(grid, [0x0A, 0x0B, 0x0C, 0x0D, 0x0F]).sum())
                sessions[sid] = {"guid": guid, "width": grid.shape[1], "height": grid.shape[0], "omt": addr,
                                 "streetTiles": streets}
                print(f"Session {sid} (GUID {guid}): {grid.shape[1]}x{grid.shape[0]}, {streets} Straßen-Tiles")
            else:
                res = read_area_rails(r, base, addr)
                if res and res[1]:
                    rails[res[0]] = res[1]
        except (OSError, ValueError) as ex:
            print(f"  übersprungen 0x{addr:x}: {ex}")
    for aid, lst in sorted(rails.items()):
        print(f"Schienen Area 0x{aid:04x} (Session {aid & 0x3F}, Insel {(aid >> 6) & 0x7F}): {len(lst)} Tiles")
    with open(os.path.join(out, "state.json"), "w", encoding="utf-8") as f:
        json.dump({"time": time.strftime("%Y-%m-%d %H:%M:%S"), "exeBase": base,
                   "sessions": {str(k): v for k, v in sorted(sessions.items())},
                   "rails": {str(k): v for k, v in sorted(rails.items())}}, f, indent=1)
    print("->", out)


if __name__ == "__main__":
    main()
