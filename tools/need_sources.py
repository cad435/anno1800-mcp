"""Was ersetzt eine Ware als Bedarf oder senkt ihren Verbrauch – und kommt das im Spielstand vor? (nur lesend)

Aufruf: python need_sources.py <datei.a7s> <Waren-GUID>
1. assets.xml (Vanilla): alle Assets, in denen die Ware als ProvidedNeed (NeedProvideNeedUpgrade), in
   GoodConsumptionUpgrade oder als Zusatzprodukt (AdditionalOutput) vorkommt.
2. Spielstand: zählt, wie oft die GUIDs dieser Assets als 4-Byte-Wert irgendwo vorkommen (alle Sessions + Meta),
   mit den Pfaden der Fundstellen.
"""
import collections
import re
import struct
import sys

from save_items import load_assets_xml, session_blobs
from savegame import FileDB, read_inner

sys.stdout.reconfigure(encoding="utf-8")


def candidates(xml, good):
    out = {}
    for m in re.finditer(r"<Asset>.*?</Asset>", xml, re.S):
        b = m.group(0)
        if good not in b:
            continue
        kinds = []
        for tag in ("NeedProvideNeedUpgrade", "GoodConsumptionUpgrade", "AdditionalOutput", "ReplaceInputs",
                    "SubstituteNeed", "ProvidedNeed"):
            for sec in re.findall(rf"<{tag}>(.*?)</{tag}>", b, re.S):
                if good in sec:
                    kinds.append(tag)
        if not kinds:
            continue
        g = re.search(r"<GUID>(\d+)</GUID>", b)
        n = re.search(r"<Name>([^<]*)</Name>", b)
        t = re.search(r"<Template>([^<]*)</Template>", b)
        if g:
            out[int(g.group(1))] = (t.group(1) if t else "?", n.group(1) if n else "?", sorted(set(kinds)), b)
    return out


def main():
    path, good = sys.argv[1], sys.argv[2]
    xml = load_assets_xml()
    cands = candidates(xml, good)
    print(len(cands), "Assets mit Wirkung auf", good)
    want = {struct.pack("<i", g): g for g in cands}
    hits = collections.defaultdict(collections.Counter)

    def scan(db, prefix):
        stack = []
        for ev, nm, depth, val in db.walk():
            if ev == "open":
                stack.append(nm)
            elif ev == "close":
                stack.pop()
            elif len(val) == 4 and val in want:
                hits[want[val]]["/".join([prefix] + stack[:6] + [nm])] += 1

    db = FileDB(read_inner(path))
    scan(db, "meta")
    for si, blob in enumerate(session_blobs(db)):
        scan(FileDB(blob), f"S{si}")
    for g, (tpl, name, kinds, block) in sorted(cands.items(), key=lambda kv: -sum(hits[kv[0]].values())):
        n = sum(hits[g].values())
        print(f"{'*' if n else ' '} {g:>7} {tpl:28s} {name[:45]:45s} {','.join(kinds):40s} im Spielstand: {n}")
        if n:
            for p, c in hits[g].most_common(6):
                print(f"        {c}× {p}")
            for sec in re.findall(r"<(?:NeedProvideNeedUpgrade|GoodConsumptionUpgrade)>(.*?)</(?:NeedProvideNeedUpgrade|GoodConsumptionUpgrade)>", block, re.S):
                print("        ", re.sub(r"\s+", " ", sec)[:400])
            tg = re.findall(r"<EffectTargets>(.*?)</EffectTargets>", block, re.S)
            if tg:
                print("         Ziele:", re.findall(r"<GUID>(\d+)</GUID>", tg[0])[:10])


if __name__ == "__main__":
    main()
