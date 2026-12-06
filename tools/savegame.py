"""Spielstand-Leser (Anno 1800 .a7s, nur lesend) – Prototyp vor der C#-Umsetzung.

Ein .a7s ist ein RDA-Archiv (Resource File V2.2) mit meta/header/gamesetup/data.a7s (je zlib). data.a7s ist ein
FileDB-Dokument (Baum aus Tags und Attributen, Namen über Wörterbücher am Dateiende). Attribute können selbst wieder
ganze FileDB-Dokumente enthalten (z. B. SessionData/BinaryData).

Aufruf: python savegame.py <datei.a7s> list                      Inhalt des Archivs
        python savegame.py <datei.a7s> tags [<inner>]             Tag-/Attributnamen mit Häufigkeit
        python savegame.py <datei.a7s> find <Name> [<inner>]      Pfade zu Tags/Attributen, die den Namen enthalten
"""
import collections
import struct
import sys
import zlib

from rda_probe import entries

sys.stdout.reconfigure(encoding="utf-8")


def read_inner(path, inner="data.a7s"):
    for e in entries(path):
        if e["name"].lower() == inner.lower():
            with open(path, "rb") as f:
                f.seek(e["offset"])
                raw = f.read(e["comp"])
            if e["flags"] & 1:
                raw = zlib.decompress(raw)
            # Spielstände: Archiv-Einträge unkomprimiert, die Datei selbst ist ein zlib-Strom
            return zlib.decompress(raw) if raw[:1] == b"\x78" else raw
    raise SystemExit(f"{inner} nicht im Archiv")


MAGICS = (b"\x08\x00\x00\x00\xfe\xff\xff\xff", b"\x08\x00\x00\x00\xfd\xff\xff\xff")   # Version 2, Version 3


class FileDB:
    """FileDB Version 2/3: Knoten = (int32 Größe, int32 ID); ID 0 = Ende Tag, 1..32767 = Tag, >= 32768 = Attribut."""

    def __init__(self, data):
        self.data = data
        if data[-8:] not in MAGICS:
            raise ValueError("kein FileDB v2/v3 (Magic fehlt)")
        tags_off, attrs_off = struct.unpack_from("<ii", data, len(data) - 16)
        self.tags = self._dict(tags_off)
        self.attrs = self._dict(attrs_off)
        self.end = tags_off

    def _dict(self, off):
        d = self.data
        count, = struct.unpack_from("<i", d, off)
        ids = struct.unpack_from(f"<{count}H", d, off + 4)
        pos = off + 4 + 2 * count
        names = []
        for _ in range(count):
            e = d.index(b"\x00", pos)
            names.append(d[pos:e].decode("utf-8", "replace"))
            pos = e + 1
        return dict(zip(ids, names))

    def name(self, i):
        return self.tags.get(i) if i < 32768 else self.attrs.get(i)

    def walk(self):
        """Liefert (Ereignis, Name, Tiefe, Inhalt): ('open', tag), ('attr', name, bytes), ('close', tag)."""
        d, pos, stack = self.data, 0, []
        while pos < self.end:
            size, ident = struct.unpack_from("<ii", d, pos)
            pos += 8
            if ident == 0:
                if not stack:
                    break
                yield "close", stack.pop(), len(stack), None
            elif ident < 32768:
                yield "open", self.tags.get(ident, f"#{ident}"), len(stack), None
                stack.append(self.tags.get(ident, f"#{ident}"))
            else:
                yield "attr", self.attrs.get(ident, f"@{ident}"), len(stack), d[pos:pos + size]
                pos += (size + 7) & ~7      # Inhalt auf 8 Byte aufgefüllt


def main():
    path, cmd = sys.argv[1], sys.argv[2]
    if cmd == "list":
        for e in entries(path):
            print(e["name"], e["size"], e["comp"], e["flags"])
        return
    inner = sys.argv[4] if cmd == "find" and len(sys.argv) > 4 else (sys.argv[3] if cmd == "tags" and len(sys.argv) > 3 else "data.a7s")
    db = FileDB(read_inner(path, inner))
    if cmd == "tags":
        cnt = collections.Counter()
        for ev, nm, depth, val in db.walk():
            if ev != "close":
                cnt[("T " if ev == "open" else "A ") + nm] += 1
        for k, v in cnt.most_common():
            print(v, k)
    elif cmd == "find":
        want = sys.argv[3].lower()
        stack, seen = [], collections.Counter()
        for ev, nm, depth, val in db.walk():
            if ev == "open":
                stack.append(nm)
            elif ev == "close":
                stack.pop()
            if ev != "close" and want in nm.lower():
                p = "/".join(stack if ev == "open" else stack + [nm])
                seen[p] += 1
        for p, n in seen.most_common(60):
            print(n, p)
    elif cmd == "dump":
        # dump <Pfadanfang> [<max Zeilen>]: Teilbaum mit Werten (int/float/Text) ausgeben
        want = sys.argv[3]
        limit = int(sys.argv[4]) if len(sys.argv) > 4 else 300
        stack, lines, inside = [], 0, None
        for ev, nm, depth, val in db.walk():
            if ev == "open":
                stack.append(nm)
            p = "/".join(stack)
            if inside is None and ev == "open" and p == want:
                inside = len(stack)
            if inside is not None and len(stack) >= inside - (1 if ev == "close" else 0):
                ind = "  " * (len(stack) - inside + (0 if ev == "attr" else 0))
                if ev == "open":
                    print(f"{ind}<{nm}>")
                elif ev == "attr":
                    print(f"{ind}  {nm} = {fmt(val)}")
                lines += 1
                if lines >= limit:
                    break
            if ev == "close":
                if inside is not None and len(stack) == inside:
                    inside = None
                    if lines >= limit:
                        break
                stack.pop()


def fmt(v):
    if len(v) == 4:
        i, = struct.unpack("<i", v)
        f, = struct.unpack("<f", v)
        return f"{i}" + (f" ({f:.4g})" if 1e-6 < abs(f) < 1e7 and abs(i) > 100000 else "")
    if len(v) == 8:
        q, = struct.unpack("<q", v)
        return f"{q} (hi {q >> 32}, lo {q & 0xffffffff})" if q > 0xffffffff else str(q)
    if len(v) in (1, 2):
        return str(int.from_bytes(v, "little"))
    try:
        t = v.decode("utf-16-le")
        if t.isprintable():
            return repr(t)
    except UnicodeDecodeError:
        pass
    return v[:48].hex() + (f"… ({len(v)} B)" if len(v) > 48 else "")


if __name__ == "__main__":
    main()
