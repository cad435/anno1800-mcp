"""Erzeugt das App-Icon (eigene Zeichnung im Anno-Stil, KEINE Spielgrafik): goldenes Medaillon, dunkles Lila,
Goldstrahlen wie das Ornamentband, Kompassrose in der Mitte. Kleine Größen (≤ 32 px) als vereinfachte Variante.

Aufruf: python make_icon.py [zielordner]   (Standard: src/Anno1800Mcp/Assets)
  -> app.ico (16–256 px) und app.png (256 px)
"""
import math
import os
import sys

import numpy as np
from PIL import Image, ImageDraw

S = 1024            # Zeichenfläche (4× Überabtastung für 256 px)
C = S / 2

GOLD_LIGHT = (255, 227, 159)
GOLD = (214, 178, 104)
GOLD_DARK = (150, 112, 52)
INK = (46, 28, 14)
PURPLE_LIGHT = (122, 80, 150)
PURPLE_DARK = (38, 20, 50)


def radial(size, inner, outer, center_shift=(0.0, 0.0)):
    """Radialer Farbverlauf inner → outer als RGBA-Bild."""
    y, x = np.mgrid[0:size, 0:size].astype(np.float32)
    cx, cy = size / 2 + center_shift[0] * size, size / 2 + center_shift[1] * size
    d = np.clip(np.hypot(x - cx, y - cy) / (size / 2), 0, 1)[..., None]
    rgb = np.array(inner, np.float32) * (1 - d) + np.array(outer, np.float32) * d
    a = np.full((size, size, 1), 255, np.float32)
    return Image.fromarray(np.concatenate([rgb, a], axis=2).astype(np.uint8), "RGBA")


def disc_mask(r):
    m = Image.new("L", (S, S), 0)
    ImageDraw.Draw(m).ellipse([C - r, C - r, C + r, C + r], fill=255)
    return m


def star(draw, points, r_long, r_short, r_waist, rot=0.0, light=GOLD_LIGHT, dark=GOLD_DARK):
    """Kompassrose: jede Spitze aus zwei Dreiecken (hell/dunkel) für einen plastischen Eindruck."""
    for k in range(points):
        a = rot + k * 2 * math.pi / points
        r = r_long if k % 2 == 0 else r_short
        tip = (C + r * math.sin(a), C - r * math.cos(a))
        left = (C + r_waist * math.sin(a - math.pi / points), C - r_waist * math.cos(a - math.pi / points))
        right = (C + r_waist * math.sin(a + math.pi / points), C - r_waist * math.cos(a + math.pi / points))
        draw.polygon([(C, C), tip, left], fill=light)
        draw.polygon([(C, C), tip, right], fill=dark)


def big_icon():
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    # Schatten
    shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    ImageDraw.Draw(shadow).ellipse([C - 488, C - 470, C + 488, C + 506], fill=(0, 0, 0, 90))
    img.alpha_composite(shadow)
    # goldener Außenring
    img.paste(radial(S, GOLD_LIGHT, GOLD_DARK, (-0.12, -0.15)), (0, 0), disc_mask(480))
    d = ImageDraw.Draw(img)
    d.ellipse([C - 480, C - 480, C + 480, C + 480], outline=INK, width=14)
    # lila Innenscheibe
    img.paste(radial(S, PURPLE_LIGHT, PURPLE_DARK, (-0.1, -0.12)), (0, 0), disc_mask(398))
    d = ImageDraw.Draw(img)
    d.ellipse([C - 398, C - 398, C + 398, C + 398], outline=INK, width=10)
    d.ellipse([C - 372, C - 372, C + 372, C + 372], outline=GOLD, width=8)
    # Goldstrahlen und Rauten wie im Ornamentband
    for k in range(32):
        a = k * 2 * math.pi / 32
        r0, r1 = (250, 360) if k % 2 == 0 else (300, 350)
        w = 7 if k % 2 == 0 else 4
        d.line([(C + r0 * math.sin(a), C - r0 * math.cos(a)), (C + r1 * math.sin(a), C - r1 * math.cos(a))], fill=GOLD, width=w)
    for k in range(8):
        a = k * 2 * math.pi / 8 + math.pi / 8
        px, py = C + 438 * math.sin(a), C - 438 * math.cos(a)
        d.polygon([(px, py - 16), (px + 12, py), (px, py + 16), (px - 12, py)], fill=INK)
    # Kompassrose
    star(d, 8, 330, 200, 58, rot=0.0)
    star(d, 8, 150, 150, 30, rot=math.pi / 8, light=(240, 210, 140), dark=(170, 128, 62))
    d.ellipse([C - 46, C - 46, C + 46, C + 46], fill=PURPLE_DARK, outline=GOLD_LIGHT, width=10)
    return img


def small_icon(size):
    """Vereinfachte Variante: dicker Goldring, lila Scheibe, vierzackiger Stern."""
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    img.paste(radial(S, GOLD_LIGHT, GOLD_DARK, (-0.12, -0.15)), (0, 0), disc_mask(500))
    d = ImageDraw.Draw(img)
    d.ellipse([C - 500, C - 500, C + 500, C + 500], outline=INK, width=40)
    img.paste(radial(S, PURPLE_LIGHT, PURPLE_DARK, (-0.1, -0.12)), (0, 0), disc_mask(360))
    d = ImageDraw.Draw(img)
    star(d, 4, 330, 330, 110, rot=0.0)
    d.ellipse([C - 70, C - 70, C + 70, C + 70], fill=PURPLE_DARK, outline=GOLD_LIGHT, width=26)
    return img.resize((size, size), Image.LANCZOS)


def main():
    out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "..", "src", "Anno1800Mcp", "Assets")
    os.makedirs(out, exist_ok=True)
    big = big_icon()
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = {s: (small_icon(s) if s <= 32 else big.resize((s, s), Image.LANCZOS)) for s in sizes}
    frames[256].save(os.path.join(out, "app.png"))
    frames[256].save(os.path.join(out, "app.ico"), format="ICO", sizes=[(s, s) for s in sizes],
                     append_images=[frames[s] for s in sizes if s != 256])
    # Vorschau aller Größen nebeneinander (nur zur Kontrolle)
    sheet = Image.new("RGBA", (sum(sizes) + 12 * len(sizes) + 12, 280), (236, 217, 172, 255))
    x = 12
    for s in sizes:
        sheet.alpha_composite(frames[s], (x, 270 - s))
        x += s + 12
    sheet.save(os.path.join(out, "..", "..", "..", "research", "icon_preview.png"))
    print("->", os.path.abspath(out))


if __name__ == "__main__":
    main()
