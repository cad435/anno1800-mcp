"""2D-Export einer Insel aus einem Welt-Schnappschuss: PNG + Anno-Designer-Layout (.ad, FileVersion 4).

Aufruf: python island_export.py <world.json> <areaId> <out_prefix> [--flip]
  Größen: Anno-Designer-Presets (GUID -> BuildBlocker), sonst 1x1.
  Position im Spiel = Gebäudemitte; bei Drehung 90°/270° werden Breite/Höhe getauscht.
  Standard: an der vertikalen Achse gespiegelt (x läuft von rechts nach links) – so stimmt das Bild mit dem Spiel überein.
  --no-mirror: ohne diese Spiegelung. --flip: zusätzlich die z-Achse spiegeln.
  --state <ordner>: deterministischer Stand aus world_state.py (grid_s<Session>.npy + state.json mit Schienen je Area).
  --grid <grid.json>: (alt) Tile-Raster-Ausschnitt aus read_tilegrid.py für Straßen.
  --rails <rails.json>: (alt) Schienen-Tiles [[x, z], …] (Spielkoordinaten).
"""
import json
import math
import os
import sys

import numpy as np
from PIL import Image, ImageDraw

PRESETS = os.path.join(os.path.dirname(__file__), "..", "research", "annodesigner", "presets.json")
GAMEDATA = os.path.join(os.environ.get("LOCALAPPDATA", ""), "Anno1800Mcp", "gamedata.json")

COLORS = [  # (Teilstring im Template, Farbe)
    ("Residence", (220, 80, 60)), ("Factory", (60, 120, 220)), ("Farm", (230, 200, 60)), ("Farmfield", (240, 220, 120)),
    ("FreeArea", (90, 170, 90)), ("Slot", (120, 90, 60)), ("Warehouse", (0, 200, 200)), ("Harbor", (0, 160, 220)),
    ("PublicService", (200, 60, 200)), ("Market", (200, 60, 200)), ("Culture", (160, 60, 220)), ("Ornamental", (150, 150, 150)),
    ("Guildhouse", (255, 140, 0)), ("CityInstitution", (255, 90, 90)), ("Powerplant", (255, 230, 0)), ("Shipyard", (0, 100, 160)),
]


CHARS = [  # (Teilstring im Template, Zeichen, Legende) – Reihenfolge = Priorität
    ("Residence", "H", "Wohnhaus"), ("Farmfield", "f", "Feld"), ("Farm", "F", "Farm"), ("FreeArea", "W", "Wald-/Freiflächenbetrieb"),
    ("Factory", "P", "Produktion"), ("Slot", "S", "Rohstoff-Slot/Mine"), ("Warehouse", "L", "Lager/Kontor"),
    ("Harbor", "K", "Hafen/Kai"), ("Market", "M", "Markt"), ("PublicService", "D", "Dienstleistung (Wirtshaus, Kirche …)"),
    ("Culture", "C", "Kultur"), ("Guildhouse", "G", "Zunft-/Rathaus"), ("CityInstitution", "I", "Institution (Feuerwehr …)"),
    ("Powerplant", "E", "Kraftwerk"), ("Shipyard", "Y", "Werft"), ("Ornamental", "o", "Ornament/Pflaster"),
]


# Straßen-Codes im Tile-Raster (Byte je Tile). 0x0A = Feldweg (am Spiel geprüft 2026-11-30), 0x0B = Pflasterstraße.
# 0x0C/0x0D selten (Bedeutung offen), 0x0F nur in der Arktis (vermutlich Arktis-Weg, ungeprüft).
STREET_CODES = {0x0A: ("-", (150, 130, 100), "Feldweg"), 0x0B: ("=", (200, 200, 190), "Pflasterstraße"),
                0x0C: ("~", (170, 160, 140), "Straße Typ 0x0C (offen)"), 0x0D: ("~", (170, 160, 140), "Straße Typ 0x0D (offen)"),
                0x0F: ("-", (180, 200, 220), "Weg Typ 0x0F (Arktis, offen)")}


def char_for(template):
    for key, ch, _ in CHARS:
        if template and key in template:
            return ch
    return "?"


def legend_for(ch):
    for _, c, text in CHARS:
        if c == ch:
            return text
    return "sonstiges Gebäude"


def color_for(template):
    for key, c in COLORS:
        if template and key in template:
            return c
    return (110, 110, 110)


def main():
    world, aid, prefix = sys.argv[1], int(sys.argv[2]), sys.argv[3]
    flip = "--flip" in sys.argv
    rails = set()
    if "--rails" in sys.argv:  # Schienen-Tiles [(x, z), ...]
        rails = {tuple(t) for t in json.load(open(sys.argv[sys.argv.index("--rails") + 1]))}
    grid = None
    if "--grid" in sys.argv:  # Tile-Raster aus read_tilegrid.py (Straßen)
        grid = json.load(open(sys.argv[sys.argv.index("--grid") + 1]))
    if "--state" in sys.argv:  # deterministischer Stand (world_state.py): ganzes Session-Raster + Schienen der Area
        state_dir = sys.argv[sys.argv.index("--state") + 1]
        state = json.load(open(os.path.join(state_dir, "state.json"), encoding="utf-8"))
        full = np.load(os.path.join(state_dir, f"grid_s{aid & 0x3F}.npy"))
        grid = {"x0": 0, "z0": 0, "w": full.shape[1], "h": full.shape[0], "tiles": full}
        rails = {(x, z) for x, z, _ in state["rails"].get(str(aid), [])}
    no_mirror = "--no-mirror" in sys.argv
    objs = json.load(open(world))["objects"]
    presets = {b["Guid"]: b for b in json.load(open(PRESETS, encoding="utf-8"))["Buildings"] if b.get("Guid")}
    names = json.load(open(GAMEDATA, encoding="utf-8"))["names"]

    island = (aid >> 6) & 0x7F
    session = aid & 0x3F
    nature_aid = (0 << 13) | (island << 6) | session
    bld = [o for o in objs if o["aid"] == aid]
    nature = [o for o in objs if o["aid"] == nature_aid]
    if not bld:
        raise SystemExit(f"Keine Objekte für Area {aid}")

    items, unknown = [], 0
    for o in bld:
        p = presets.get(o["guid"])
        w, h = (p["BuildBlocker"]["x"], p["BuildBlocker"]["z"]) if p else (1, 1)
        if not p:
            unknown += 1
        quarter = round(o["rot"] / (math.pi / 2)) % 4
        if quarter in (1, 3):
            w, h = h, w
        n = names.get(str(o["guid"])) or {}
        # Farbe nach eigenem Template (Presets führen z. B. Wohnhäuser als "RoofColFace"), Presets nur für Größe/Icon.
        template = n.get("t") or (p or {}).get("Template") or "?"
        items.append({"x": o["x"] - w / 2, "z": o["z"] - h / 2, "w": w, "h": h, "guid": o["guid"],
                      "template": template, "ident": (p or {}).get("Identifier") or n.get("n") or str(o["guid"]),
                      "icon": (p or {}).get("IconFileName", "").replace(".png", ""),
                      "name": n.get("de") or n.get("n") or str(o["guid"]), "sizeKnown": p is not None})

    # Natur nur in der Nähe der Gebäude (die Natur-Area kann über die halbe Session verstreut sein)
    bx0, bx1 = min(i["x"] for i in items) - 20, max(i["x"] + i["w"] for i in items) + 20
    bz0, bz1 = min(i["z"] for i in items) - 20, max(i["z"] + i["h"] for i in items) + 20
    nature = [o for o in nature if bx0 <= o["x"] <= bx1 and bz0 <= o["z"] <= bz1]
    pts = [(i["x"], i["z"]) for i in items] + [(i["x"] + i["w"], i["z"] + i["h"]) for i in items] + [(o["x"], o["z"]) for o in nature]
    minx, minz = math.floor(min(p[0] for p in pts)) - 2, math.floor(min(p[1] for p in pts)) - 2
    maxx, maxz = math.ceil(max(p[0] for p in pts)) + 2, math.ceil(max(p[1] for p in pts)) + 2
    W, H = maxx - minx, maxz - minz

    def tz(z, h=0):  # Ziel-y (oben = 0)
        return (maxz - (z + h)) if flip else (z - minz)

    def tx(x, w=0):  # Ziel-x: Spielkoordinate x läuft im Bild von rechts nach links (am Spiel geprüft 2026-11-30)
        return (x - minx) if no_mirror else (maxx - (x + w))

    # Straßen-Tiles im Inselbereich aus dem Raster
    streets = []
    if grid:
        for zz in range(minz, maxz):
            gz = zz - grid["z0"]
            if not 0 <= gz < grid["h"]:
                continue
            row = grid["tiles"][gz]
            for xx in range(minx, maxx):
                gx = xx - grid["x0"]
                if 0 <= gx < grid["w"] and row[gx] in STREET_CODES:
                    streets.append((xx, zz, int(row[gx])))

    # PNG
    s = 6
    img = Image.new("RGB", (W * s, H * s), (24, 40, 64))
    d = ImageDraw.Draw(img)
    for o in nature:
        cx, cy = tx(o["x"]) * s, tz(o["z"]) * s
        d.rectangle([cx - 2, cy - 2, cx + 2, cy + 2], fill=(55, 75, 50))
    for xx, zz, code in streets:
        x0, y0 = tx(xx, 1) * s, tz(zz, 1) * s
        d.rectangle([x0, y0, x0 + s - 1, y0 + s - 1], fill=STREET_CODES[code][1])
    rails_here = sorted((x, z) for x, z in rails if minx <= x < maxx and minz <= z < maxz)
    street_tiles = {(xx, zz) for xx, zz, _ in streets}
    for xx, zz in rails_here:
        x0, y0 = tx(xx, 1) * s, tz(zz, 1) * s
        d.rectangle([x0, y0, x0 + s - 1, y0 + s - 1], fill=(160, 20, 20))
        d.line([x0, y0 + s // 2, x0 + s - 1, y0 + s // 2], fill=(60, 60, 60))
    for i in sorted(items, key=lambda i: -(i["w"] * i["h"])):
        x0, y0 = tx(i["x"], i["w"]) * s, tz(i["z"], i["h"]) * s
        d.rectangle([x0, y0, x0 + i["w"] * s - 1, y0 + i["h"] * s - 1], fill=color_for(i["template"]), outline=(20, 20, 20))
    img.save(prefix + ".png")

    # Anno-Designer-Layout v4
    ad_objects = []
    for i in items:
        r, g, b = color_for(i["template"])
        ad_objects.append({
            "Identifier": i["ident"], "Label": i["name"],
            "Position": f"{int(round(tx(i['x'], i['w'])))},{int(round(tz(i['z'], i['h'])))}",
            "Size": f"{i['w']},{i['h']}", "Icon": i["icon"], "Template": i["template"],
            "Color": {"A": 255, "R": r, "G": g, "B": b}, "Borderless": False, "Road": False,
            "Radius": 0.0, "InfluenceRange": 0.0, "PavedStreet": False,
        })
    with open(prefix + ".ad", "w", encoding="utf-8") as f:
        json.dump({"FileVersion": 4, "Objects": ad_objects}, f, ensure_ascii=False)
    # Textform für Agenten: Zeichen-Karte (1 Zeichen = 1 Tile, gleiche Ausrichtung wie PNG) + Gebäudeliste
    grid_txt = [[" "] * W for _ in range(H)]
    for o in nature:
        gx, gy = int(tx(o["x"])), int(tz(o["z"]))
        if 0 <= gx < W and 0 <= gy < H:
            grid_txt[gy][gx] = "."
    used = {}
    for xx, zz, code in streets:
        gx, gy = int(tx(xx, 1)), int(tz(zz, 1))
        if 0 <= gx < W and 0 <= gy < H:
            grid_txt[gy][gx] = STREET_CODES[code][0]
            used[STREET_CODES[code][0]] = STREET_CODES[code][2]
    for xx, zz in rails_here:
        gx, gy = int(tx(xx, 1)), int(tz(zz, 1))
        if 0 <= gx < W and 0 <= gy < H:
            crossing = (xx, zz) in street_tiles
            grid_txt[gy][gx] = "+" if crossing else "#"
            used["+" if crossing else "#"] = "Bahnübergang" if crossing else "Schiene"
    for i in sorted(items, key=lambda i: -(i["w"] * i["h"])):
        ch = char_for(i["template"])
        used[ch] = legend_for(ch)
        x0, y0 = int(round(tx(i["x"], i["w"]))), int(round(tz(i["z"], i["h"])))
        for yy in range(y0, y0 + i["h"]):
            for xx in range(x0, x0 + i["w"]):
                if 0 <= xx < W and 0 <= yy < H:
                    grid_txt[yy][xx] = ch
    with open(prefix + ".txt", "w", encoding="utf-8") as f:
        f.write(f"# Insel-Karte Area {aid} (Session {session}, Insel {island}) – {W}x{H} Tiles, 1 Zeichen = 1 Tile\n")
        f.write("# Ausrichtung wie im Spiel (Draufsicht). Spalte = X (0 links), Zeile = Y (0 oben).\n")
        f.write("# Spiel→Karte: X = maxX - Spiel-x, Y = Spiel-z - minZ (Spiel-Koordinaten = Gebäudemitte).\n")
        f.write(f"# minX={minx} maxX={maxx} minZ={minz} maxZ={maxz}\n")
        f.write("# Legende: " + "  ".join(f"{k}={v}" for k, v in sorted(used.items())) + "  .=Natur/Baum  (leer)=frei/Wasser/unbekannt\n")
        f.write("# Straßen: " + (f"{len(streets)} Tiles aus dem Tile-Raster der Session"
                                 if grid else "nicht enthalten (ohne --grid)") + "\n")
        f.write("     " + "".join(str((x // 10) % 10) if x % 10 == 0 else " " for x in range(W)) + "\n")
        for y, row in enumerate(grid_txt):
            f.write(f"{y:4d} " + "".join(row).rstrip() + "\n")
    buildings = [{
        "name": i["name"], "guid": i["guid"], "template": i["template"],
        "x": int(round(tx(i["x"], i["w"]))), "y": int(round(tz(i["z"], i["h"]))), "w": i["w"], "h": i["h"],
        "sizeKnown": i["sizeKnown"],
    } for i in items]
    with open(prefix + ".json", "w", encoding="utf-8") as f:
        json.dump({"areaId": aid, "session": session, "island": island, "width": W, "height": H,
                   "coords": "x/y = linke obere Ecke in Karten-Tiles (wie .txt/.png), w/h = Größe in Tiles",
                   "transform": {"minX": minx, "maxX": maxx, "minZ": minz, "maxZ": maxz, "mirroredX": not no_mirror, "flippedZ": flip},
                   "streets": [{"x": int(tx(xx, 1)), "y": int(tz(zz, 1)), "code": code} for xx, zz, code in streets],
                   "rails": [{"x": int(tx(xx, 1)), "y": int(tz(zz, 1)), "crossing": (xx, zz) in street_tiles} for xx, zz in rails_here],
                   "buildings": sorted(buildings, key=lambda b: (b["y"], b["x"]))}, f, ensure_ascii=False, indent=1)

    print(f"Area {aid}: {len(items)} Gebäude ({unknown} ohne Preset-Größe), {len(nature)} Natur-Objekte, "
          f"{W}x{H} Tiles -> {prefix}.png / .ad / .txt / .json")


if __name__ == "__main__":
    main()
