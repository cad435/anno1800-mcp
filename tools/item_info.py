"""Items genauer: Wirkung (Zusatzprodukt, Ersatz-Eingang, Produktivität), Ziele und wo sie im Spielstand stecken (nur lesend).

Aufruf: python item_info.py <datei.a7s> <Item-GUID> [<Item-GUID> …]
Fundorte im Spielstand: eingesetzt in einem Gebäude (Sockel), im Item-Lager einer Insel (AreaItemManager),
im Angebot eines Händlers (Trader/offeredItems), auf Schiffen (ItemContainer eines Schiffs).
"""
import json
import os
import re
import struct
import sys

from save_items import load_assets_xml, session_blobs
from savegame import FileDB, read_inner

sys.stdout.reconfigure(encoding="utf-8")


def names():
    d = json.load(open(os.path.join(os.environ["LOCALAPPDATA"], "Anno1800Mcp", "gamedata.json"), encoding="utf-8"))["names"]
    return lambda g: ((d.get(str(g)) or {}).get("de") or (d.get(str(g)) or {}).get("en") or str(g)) if isinstance(d.get(str(g)), dict) else str(g)


def block(xml, g):
    m = re.search(r"<GUID>%d</GUID>" % g, xml)
    if not m:
        return ""
    return xml[xml.rfind("<Asset>", 0, m.start()):xml.find("</Asset>", m.end())]


def xml_name(xml, g):
    m = re.search(r"<GUID>%d</GUID>\s*<Name>([^<]*)</Name>" % g, xml)
    return m.group(1) if m else "?"


def main():
    path = sys.argv[1]
    items = [int(a) for a in sys.argv[2:]]
    nm = names()
    xml = load_assets_xml()
    for g in items:
        b = block(xml, g)
        tg = re.findall(r"<EffectTargets>(.*?)</EffectTargets>", b, re.S)
        targets = [int(t) for t in re.findall(r"<GUID>(\d+)</GUID>", tg[0])] if tg else []
        print("=" * 8, g, nm(g), f"[{xml_name(xml, g)}]", re.search(r"<Rarity>(\w+)", b).group(1) if "<Rarity>" in b else "")
        print("   Ziele:", ", ".join(f"{t} {nm(t) if nm(t) != str(t) else xml_name(xml, t)}" for t in targets))
        for sec in ("AdditionalOutput", "ReplaceInputs", "ProductivityUpgrade", "InputAmountUpgrade", "NeededAreaPercentUpgrade"):
            for s in re.findall(rf"<{sec}>(.*?)</{sec}>", b, re.S):
                t = re.sub(r"\s+", " ", s).strip()
                t = re.sub(r"(\d{5,})", lambda m: f"{m.group(1)}[{nm(int(m.group(1)))}]", t)
                print(f"   {sec}: {t[:300]}")

    want = {struct.pack("<i", g): g for g in items}
    db = FileDB(read_inner(path))
    for si, blob in enumerate(session_blobs(db)):
        sdb = FileDB(blob)
        stack, obj_guid, obj_area = [], None, None
        for ev, n, depth, val in sdb.walk():
            if ev == "open":
                stack.append(n)
            elif ev == "close":
                stack.pop()
            else:
                if len(stack) == 7 and stack[1] == "AreaManagers" and stack[5] == "objects" and n == "guid":
                    obj_guid, = struct.unpack("<i", val)
                    obj_area = stack[2]
                if len(val) == 4 and val in want:
                    g = want[val]
                    p = "/".join(stack)
                    if "objects/#1" in p and len(stack) > 7:
                        where = f"in Gebäude/Objekt {obj_guid} {nm(obj_guid)} ({obj_area})"
                    elif "AreaItemManager" in p:
                        where = f"Item-Lager {stack[2]}"
                    elif "ItemSessionManager" in p:
                        continue
                    else:
                        where = p
                    print(f"   S{si}: {g} {nm(g)} → {where}  [{'/'.join(stack[-3:])}/{n}]")


if __name__ == "__main__":
    main()
