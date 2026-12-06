"""Eingesetzte Items (Sockel) je Gebäude aus einem Spielstand und deren Wirkungen auf eine Ware (nur lesend).

Aufruf: python save_items.py <datei.a7s> <Waren-GUID> [<AreaID> …]
  Liest alle Gebäude mit SocketContainer/SocketItems in den Inseln (AreaManager_<AreaID>) aller Sessions, sammelt die
  Item-GUIDs und sucht in assets.xml (RDA, Vanilla) bei diesen Items nach der Waren-GUID (Zusatzprodukt, Bedarf
  ersetzen/erfüllen, Verbrauch senken …). Gibt die Treffer mit dem passenden XML-Ausschnitt aus.
"""
import collections
import re
import struct
import sys
import zlib

from rda_index import MAINDATA, build_index
from savegame import FileDB, read_inner

sys.stdout.reconfigure(encoding="utf-8")


def session_blobs(db):
    stack = []
    for ev, nm, depth, val in db.walk():
        if ev == "open":
            stack.append(nm)
        elif ev == "close":
            stack.pop()
        elif nm == "BinaryData" and "/".join(stack).endswith("GameSessions/#1/SessionData"):
            yield val


def socket_items(sdb, areas):
    """(AreaID, Gebäude-GUID, Objekt-ID, [Item-GUIDs]) für Gebäude mit belegten Sockeln."""
    stack, obj, out = [], None, []
    for ev, nm, depth, val in sdb.walk():
        if ev == "open":
            stack.append(nm)
            if len(stack) == 6 and stack[4] == "GameObject" and stack[5] == "objects":
                pass
            if len(stack) == 7 and stack[5] == "objects" and stack[1] == "AreaManagers":
                aid = int(stack[2].split("_")[1]) if stack[2].startswith("AreaManager_") else 0
                obj = {"aid": aid, "guid": None, "id": None, "items": []} if (not areas or aid in areas) else None
        elif ev == "close":
            if obj is not None and len(stack) == 7:
                if obj["items"]:
                    out.append(obj)
                obj = None
            stack.pop()
        elif obj is not None:
            if len(stack) == 7 and nm == "guid":
                obj["guid"], = struct.unpack("<i", val)
            elif len(stack) == 7 and nm == "ID" and len(val) == 8:
                obj["id"], = struct.unpack("<q", val)
            elif nm == "GUID" and "SocketItems" in stack and len(val) == 4 and stack[-1] == "#1":
                g, = struct.unpack("<i", val)
                if g:
                    obj["items"].append(g)
    return out


def load_assets_xml():
    arch, e = build_index()["data/config/export/main/asset/assets.xml"]
    with open(MAINDATA + "\\" + arch, "rb") as f:
        if e["mr"] and e["flags"] & 1:
            f.seek(e["mr"][0])
            blob = zlib.decompress(f.read(e["mr"][1]))
            return blob[e["offset"]:e["offset"] + e["size"]].decode("utf-8", "replace")
        f.seek(e["offset"])
        raw = f.read(e["comp"])
        return (zlib.decompress(raw) if e["flags"] & 1 else raw).decode("utf-8", "replace")


def main():
    path, good = sys.argv[1], sys.argv[2]
    areas = {int(a) for a in sys.argv[3:]}
    db = FileDB(read_inner(path))
    found = []
    for si, blob in enumerate(session_blobs(db)):
        for o in socket_items(FileDB(blob), areas):
            o["session"] = si
            found.append(o)
    used = collections.Counter(g for o in found for g in o["items"])
    print(f"{len(found)} Gebäude mit Items, {len(used)} verschiedene Items")

    xml = load_assets_xml()
    hits = {}
    for g in used:
        m = re.search(r"<GUID>%d</GUID>" % g, xml)
        if not m:
            continue
        start = xml.rfind("<Asset>", 0, m.start())
        end = xml.find("</Asset>", m.end())
        block = xml[start:end]
        if good in block:
            hits[g] = block
    names = {}
    for g in set(list(hits)) | {o["guid"] for o in found}:
        m = re.search(r"<GUID>%d</GUID>\s*<Name>([^<]*)</Name>" % g, xml)
        names[g] = m.group(1) if m else "?"
    for g, block in hits.items():
        print("=" * 30, g, names.get(g))
        for o in found:
            if g in o["items"]:
                print(f"   steckt in: Area {o['aid']} Session {o['session']} Gebäude {o['guid']} ({names.get(o['guid'])}) Objekt {o['id'] & 0xffffffff if o['id'] else '?'}")
        for line in block.splitlines():
            if good in line or any(k in line for k in ("<Template>", "Upgrade>", "Need", "Consumption", "Output", "Substitute", "Provide")):
                print("     ", line.strip()[:160])


if __name__ == "__main__":
    main()
