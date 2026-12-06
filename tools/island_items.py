"""Eingesetzte Items einer Insel, die auf bestimmte Gebäudetypen wirken (Ziel-Pools aufgelöst), mit Wirkung (nur lesend).

Aufruf: python island_items.py <datei.a7s> <AreaID> <Gebäude-GUID> [<Gebäude-GUID> …]
Zeigt je Item: in welchem Gebäude es steckt (Handelskammer, Rathaus …), welche der gefragten Gebäudetypen es erreicht
(laut Zielliste – die Reichweite des Sockelgebäudes prüft das Skript NICHT) und die Wirkung (Produktivität,
Zusatzprodukt mit Zyklus, Ersatz-Eingang, Eingangsmenge).
"""
import json
import os
import re
import sys

from save_items import load_assets_xml, session_blobs, socket_items
from savegame import FileDB, read_inner

sys.stdout.reconfigure(encoding="utf-8")


def main():
    path, area = sys.argv[1], int(sys.argv[2])
    wanted = {int(a) for a in sys.argv[3:]}
    d = json.load(open(os.path.join(os.environ["LOCALAPPDATA"], "Anno1800Mcp", "gamedata.json"), encoding="utf-8"))["names"]

    def nm(g):
        n = d.get(str(g))
        return (n.get("de") or n.get("en") or str(g)) if isinstance(n, dict) else str(g)

    xml = load_assets_xml()
    cache = {}

    def block(g):
        if g not in cache:
            m = re.search(r"<GUID>%d</GUID>" % g, xml)
            cache[g] = xml[xml.rfind("<Asset>", 0, m.start()):xml.find("</Asset>", m.end())] if m else ""
        return cache[g]

    def expand(g, depth=0):
        """Ziel-GUID → Gebäude-GUIDs (ItemEffectTargetPool rekursiv)."""
        b = block(g)
        pool = re.search(r"<ItemEffectTargetPool>.*?<EffectTargetGUIDs>(.*?)</EffectTargetGUIDs>", b, re.S)
        if pool and depth < 6:
            out = set()
            for t in re.findall(r"<GUID>(\d+)</GUID>", pool.group(1)):
                out |= expand(int(t), depth + 1)
            return out
        return {g}

    db = FileDB(read_inner(path))
    found = []
    for blob in session_blobs(db):
        found += socket_items(FileDB(blob), {area})
    print(f"{len(found)} Gebäude mit Items auf Area {area}")
    for o in found:
        for it in o["items"]:
            b = block(it)
            tg = re.findall(r"<EffectTargets>(.*?)</EffectTargets>", b, re.S)
            targets = set()
            for t in (re.findall(r"<GUID>(\d+)</GUID>", tg[0]) if tg else []):
                targets |= expand(int(t))
            hit = targets & wanted
            if not hit:
                continue
            eff = []
            for sec in ("ProductivityUpgrade", "AdditionalOutput", "ReplaceInputs", "InputAmountUpgrade"):
                for s in re.findall(rf"<{sec}>(.*?)</{sec}>", b, re.S):
                    t = re.sub(r"\s+", " ", s).strip()
                    t = re.sub(r"(\d{5,})", lambda m: f"{nm(int(m.group(1)))}", t)
                    eff.append(f"{sec}: {t[:220]}")
            print(f"* {nm(it)} ({it}) in {nm(o['guid'])} Objekt {o['id'] & 0xffffffff} → wirkt auf {', '.join(nm(h) for h in hit)}")
            for e in eff:
                print("     ", e)


if __name__ == "__main__":
    main()
