"""Welt-Schnappschuss (nur lesend): alle Spielobjekte mit GUID, OID, Position, Drehung.

Grundlage (2026-11-30, Ubisoft-Exe ts=1731334369):
  Spielobjekt: +0x00 vtable (= Exe-Basis + 0x510A730), +0x08 GUID (u32), +0x28 OID (u64),
               +0x40 x, +0x44 Höhe, +0x48 z, +0x4C Drehung (Bogenmaß) – floats.
Ablauf: Speicher nach dem vtable-Wert durchsuchen, jeden Treffer auslesen und plausibilisieren.

Aufruf: python world_snapshot.py [out.json]
"""
import json
import struct
import sys
import time

from memread import Reader
from memscan import regions
from pipe_call import call

VTABLE_OFFSET = 0x510A730


def exe_base():
    reply = call("ping")
    return int(reply.split("base=")[1].split()[0], 16)


def scan_via_dll():
    """Schneller Weg: Proxy-DLL (>= 0.2.0) scannt im Spielprozess und schreibt mcp-bridge\\objects.bin."""
    import os
    reply = call(f"objects {VTABLE_OFFSET:x}")
    if not reply.startswith("ok"):
        return None, reply
    path = os.path.join(os.environ["USERPROFILE"], "Documents", "Anno 1800", "mcp-bridge", "objects.bin")
    data = open(path, "rb").read()
    if data[:4] != b"AOBJ":
        return None, "objects.bin ungültig"
    count, = struct.unpack_from("<I", data, 4)
    objects = []
    for k in range(count):
        oid, addr, guid, x, y, z, rot = struct.unpack_from("<QQIffff", data, 8 + 36 * k)
        if -1 <= x < 10000 and -1 <= z < 10000:
            objects.append({"oid": oid, "aid": (oid >> 32) & 0xFFFF, "obj": oid & 0xFFFFFFFF, "guid": guid,
                            "x": round(x, 3), "z": round(z, 3), "y": round(y, 3), "rot": round(rot, 4), "addr": addr})
    return objects, reply


def main():
    base = exe_base()
    t0 = time.time()
    objects, info = scan_via_dll()
    if objects is not None:
        print(f"DLL-Scan: {info} -> {len(objects)} Objekte in {time.time() - t0:.1f} s")
        finish(objects, base)
        return
    print(f"DLL-Scan nicht verfügbar ({info}), langsamer Scan von außen …")
    vtable = base + VTABLE_OFFSET
    needle = struct.pack("<Q", vtable)
    r = Reader()
    t0 = time.time()
    objects, scanned = [], 0
    for rb, size in regions(r):
        off = 0
        while off < size:
            n = min(1 << 24, size - off)
            try:
                data = r.read(rb + off, n)
            except OSError:
                break
            scanned += len(data)
            i = data.find(needle)
            while i != -1:
                if i % 8 == 0 and i + 0x50 <= len(data):
                    guid, = struct.unpack_from("<I", data, i + 0x08)
                    oid, = struct.unpack_from("<Q", data, i + 0x28)
                    x, y, z, rot = struct.unpack_from("<4f", data, i + 0x40)
                    if guid and oid and -1 <= x < 10000 and -1 <= z < 10000:
                        aid = (oid >> 32) & 0xFFFF
                        objects.append({"oid": oid, "aid": aid, "obj": oid & 0xFFFFFFFF, "guid": guid,
                                        "x": round(x, 3), "z": round(z, 3), "y": round(y, 3), "rot": round(rot, 4),
                                        "addr": rb + off + i})
                i = data.find(needle, i + 1)
            off += n
    print(f"{scanned / 1e9:.1f} GB in {time.time() - t0:.1f} s")
    finish(objects, base)


def finish(objects, base):
    by_area = {}
    for o in objects:
        by_area[o["aid"]] = by_area.get(o["aid"], 0) + 1
    print(f"{len(objects)} Objekte, {len(by_area)} Areas")
    for aid, n in sorted(by_area.items(), key=lambda kv: -kv[1])[:20]:
        print(f"  Area {aid:5d} (Session {aid & 0xF}, Insel {(aid >> 6) & 0x7F}, Index {aid >> 13}): {n}")
    if len(sys.argv) > 1:
        with open(sys.argv[1], "w", encoding="utf-8") as f:
            json.dump({"time": time.strftime("%Y-%m-%d %H:%M:%S"), "exeBase": base, "objects": objects}, f)
        print("->", sys.argv[1])


if __name__ == "__main__":
    main()
