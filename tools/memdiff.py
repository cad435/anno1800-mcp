"""Vorher-Nachher-Speichervergleich (nur lesend) – findet Speicher, der sich durch eine Spielaktion ändert.

Ablauf (Beispiel Straßenstück):
  python memdiff.py snap A0          # vorher
  python memdiff.py snap A1          # vorher, ein paar Sekunden später (Rauschen erkennen)
  -- Aktion im Spiel (Straße bauen) --
  python memdiff.py after B A0 A1    # Kandidatenseiten bestimmen und deren Inhalt sichern
  -- Aktion rückgängig (Straße abreißen) --
  python memdiff.py revert C B A1    # Seiten, die exakt zurückspringen + Byte-Unterschiede B vs. C
Zweite Runde (Rauschen eliminieren): gleiche Seitenmenge mehrfach erfassen und konsistente Wechsel suchen:
  python memdiff.py capture C B      # Inhalt der Seiten aus B.pages jetzt erfassen (Zustand ohne Straße)
  -- Straße erneut bauen --  python memdiff.py capture D B
  -- erneut abreißen --      python memdiff.py capture E B
  python memdiff.py toggles B C D E  # Bytes mit B==D, C==E, B!=C
Pickle-Dateien entstehen nur lokal durch dieses Skript (vertrauenswürdig).
Daten: research/memdiff/<name>.pkl (Prüfsummen je 4-KB-Seite), <name>.pages.pkl (Seiteninhalte).
"""
import os
import pickle
import sys
import time
import zlib

from memread import Reader
from memscan import regions

PAGE = 4096
DIR = os.path.join(os.path.dirname(__file__), "..", "research", "memdiff")


def snapshot(r):
    """{page_addr: crc32} über allen privaten RW-Speicher."""
    crcs = {}
    for rb, size in regions(r):
        off = 0
        while off < size:
            n = min(1 << 24, size - off)
            try:
                data = r.read(rb + off, n)
            except OSError:
                off += n
                continue
            for p in range(0, len(data) - PAGE + 1, PAGE):
                crcs[rb + off + p] = zlib.crc32(data[p:p + PAGE])
            off += n
    return crcs


def save(name, obj, suffix=".pkl"):
    os.makedirs(DIR, exist_ok=True)
    with open(os.path.join(DIR, name + suffix), "wb") as f:
        pickle.dump(obj, f, protocol=pickle.HIGHEST_PROTOCOL)


def load(name, suffix=".pkl"):
    with open(os.path.join(DIR, name + suffix), "rb") as f:
        return pickle.load(f)


def main():
    cmd = sys.argv[1]
    r = Reader()
    t0 = time.time()
    if cmd == "snap":
        s = snapshot(r)
        save(sys.argv[2], s)
        print(f"{sys.argv[2]}: {len(s)} Seiten ({len(s) * PAGE / 1e9:.1f} GB) in {time.time() - t0:.0f} s")
    elif cmd == "after":
        b_name, a0, a1 = sys.argv[2], load(sys.argv[3]), load(sys.argv[4])
        b = snapshot(r)
        save(b_name, b)
        stable = {p for p, c in a1.items() if a0.get(p) == c}
        cand = [p for p in stable if p in b and b[p] != a1[p]]
        pages = {}
        for p in cand:
            try:
                pages[p] = r.read(p, PAGE)
            except OSError:
                pass
        save(b_name, pages, ".pages.pkl")
        print(f"stabil vorher: {len(stable)} Seiten, davon nach der Aktion geändert: {len(cand)} "
              f"(Inhalt gesichert: {len(pages)}) in {time.time() - t0:.0f} s")
    elif cmd == "capture":
        name, src = sys.argv[2], load(sys.argv[3], ".pages.pkl")
        pages = {}
        for p in src:
            try:
                pages[p] = r.read(p, PAGE)
            except OSError:
                pass
        save(name, pages, ".pages.pkl")
        print(f"{name}: {len(pages)} Seiten erfasst ({time.time() - t0:.1f} s)")
    elif cmd == "toggles":
        b, c, d, e = (load(n, ".pages.pkl") for n in sys.argv[2:6])
        found = []
        for p in b:
            if not all(p in x for x in (c, d, e)):
                continue
            pb, pc, pd, pe = b[p], c[p], d[p], e[p]
            if pb == pc:
                continue
            for i in range(PAGE):
                if pb[i] != pc[i] and pb[i] == pd[i] and pc[i] == pe[i]:
                    found.append((p + i, pb[i], pc[i]))
        save("toggles", found, ".result.pkl")
        print(f"{len(found)} Bytes wechseln konsistent (mit Straße / ohne Straße):")
        for a, vb, vc in found[:80]:
            print(f"  0x{a:x}: mit {vb:3d} (0x{vb:02x})  ohne {vc:3d} (0x{vc:02x})")
    elif cmd == "revert":
        c_name, b_pages, a1 = sys.argv[2], load(sys.argv[3], ".pages.pkl"), load(sys.argv[4])
        hits = []
        for p, old in b_pages.items():
            try:
                now = r.read(p, PAGE)
            except OSError:
                continue
            if zlib.crc32(now) == a1.get(p):  # exakt auf den Zustand vor der Aktion zurück
                diffs = [i for i in range(PAGE) if now[i] != old[i]]
                hits.append((p, diffs, old, now))
        save(c_name, hits, ".revert.pkl")
        print(f"{len(hits)} Seiten springen exakt zurück ({time.time() - t0:.0f} s)")
        for p, diffs, old, now in sorted(hits, key=lambda h: len(h[1]))[:40]:
            spans = []
            for i in diffs:
                if spans and i - spans[-1][1] <= 8:
                    spans[-1][1] = i
                else:
                    spans.append([i, i])
            desc = ", ".join(f"+{a:03x}..{b:03x}: {old[a:b + 1].hex()} -> {now[a:b + 1].hex()}" for a, b in spans[:4])
            print(f"  0x{p:x}: {len(diffs)} Bytes  {desc[:220]}")


if __name__ == "__main__":
    main()
