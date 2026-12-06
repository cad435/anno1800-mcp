"""Index aller Anno-1800-RDA-Archive (nur lesend): welche Datei liegt in welchem Archiv (spätere Archive überschreiben
frühere, gelöschte Einträge (Flag 8) entfernen eine Datei). Prototyp für den C#-Leser der App.

Aufruf: python rda_index.py <suchmuster> [<suchmuster> …]   (Teilstrings, Groß/klein egal)
"""
import os
import re
import sys

from rda_probe import entries

MAINDATA = r"H:\Uplay\Library\Anno 1800\maindata"


def archive_order(name):
    m = re.match(r"data(\d+)\.rda$", name)
    return int(m.group(1)) if m else -1


def build_index():
    index = {}
    for name in sorted((n for n in os.listdir(MAINDATA) if archive_order(n) >= 0), key=archive_order):
        path = os.path.join(MAINDATA, name)
        for e in entries(path):
            if e["flags"] & 8:
                index.pop(e["name"].lower(), None)
            else:
                index[e["name"].lower()] = (name, e)
    return index


def main():
    pats = [p.lower() for p in sys.argv[1:]]
    index = build_index()
    print(len(index), "Dateien im Index")
    for p in pats:
        hits = [k for k in index if p in k]
        print(f"{p}: {len(hits)} Treffer")
        for k in sorted(hits)[:12]:
            arch, e = index[k]
            print(f"   {arch:12s} {e['size']:9d}  {k}")


if __name__ == "__main__":
    main()
