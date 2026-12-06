"""Signaturen der Lua-TextSources aus der Spiel-Doku data/config/http/textsourcelist.json (im RDA-Archiv, nur lesend).

Aufruf: python textsources.py <Klasse oder Teilstring> [<Alias-Filter>]
Beispiel: python textsources.py CTradeContractManager
          python textsources.py CUnlockManager Unlock
Die Datei enthält je Klasse die Funktionen mit Rückgabetyp, Kommentar und Argument-Typen – die Quelle der Wahrheit,
bevor man eine TextSource-Funktion mit Argumenten aufruft (falsche Argumente können die Lua-Engine abschießen).
"""
import re
import sys
import zlib

from rda_index import MAINDATA, build_index

sys.stdout.reconfigure(encoding="utf-8")


def load():
    arch, e = build_index()["data/config/http/textsourcelist.json"]
    with open(MAINDATA + "\\" + arch, "rb") as f:
        if e["mr"] and e["flags"] & 1:
            f.seek(e["mr"][0])
            blob = zlib.decompress(f.read(e["mr"][1]))
            return blob[e["offset"]:e["offset"] + e["size"]].decode("utf-8", "replace")
        f.seek(e["offset"])
        raw = f.read(e["comp"])
        return (zlib.decompress(raw) if e["flags"] & 1 else raw).decode("utf-8", "replace")


ENTRY = re.compile(r'"Alias"\s*:\s*"([^"]*)".*?"ReturnType"\s*:\s*"([^"]*)".*?"Comment"\s*:\s*"((?:[^"\\]|\\.)*)"'
                   r'.*?"Arguments"\s*:\s*\{(.*?)\n\t\t\t\}', re.S)
ARG = re.compile(r'"(\w+)"\s*:\s*\{\s*"Type"\s*:\s*"([^"]*)"')


def main():
    text = load()
    want = sys.argv[1]
    flt = sys.argv[2].lower() if len(sys.argv) > 2 else None
    for m in re.finditer(r'\n\t"(\w*' + re.escape(want) + r'\w*)"\s*:\s*\n\t\[', text):
        start = m.end()
        end = text.find('\n\t]', start)
        print(f"== {m.group(1)}")
        for e in ENTRY.finditer(text[start:end]):
            if flt and flt not in e.group(1).lower():
                continue
            args = ", ".join(f"{a}: {t}" for a, t in ARG.findall(e.group(4)))
            comment = e.group(3).replace("\\n", " ").replace('\\"', '"')
            print(f"  {e.group(1)}({args}) -> {e.group(2)}" + (f"   // {comment[:400]}" if comment else ""))


if __name__ == "__main__":
    main()
