"""Rendert Speicher um eine Adresse als 1-Bit-Bild (1 Bit = 1 Pixel) für mehrere Zeilenbreiten. Nur lesend.

Aufruf: python render_bitmap.py <hexaddr> <out_prefix> [bytes_davor_und_danach]
Erzeugt <out_prefix>_w<bytes_pro_zeile>.png; die geänderte Adresse wird rot markiert.
"""
import sys

from PIL import Image

from memread import Reader
from memscan import MBI, k32
import ctypes


def region_of(r, addr):
    mbi = MBI()
    k32.VirtualQueryEx(r.h, ctypes.c_void_p(addr), ctypes.byref(mbi), ctypes.sizeof(mbi))
    return mbi.BaseAddress, mbi.RegionSize


def main():
    addr = int(sys.argv[1], 16)
    prefix = sys.argv[2]
    span = int(sys.argv[3]) if len(sys.argv) > 3 else 1 << 18
    r = Reader()
    rb, rs = region_of(r, addr)
    start = max(rb, addr - span)
    end = min(rb + rs, addr + span)
    data = r.read(start, end - start)
    print(f"Region 0x{rb:x} Größe {rs:#x}; gelesen 0x{start:x}..0x{end:x}")
    for bpr in (128, 192, 256, 320, 384, 512, 640, 768):
        rows = len(data) // bpr
        img = Image.new("RGB", (bpr * 8, rows), (0, 0, 0))
        px = img.load()
        for y in range(rows):
            row = data[y * bpr:(y + 1) * bpr]
            for xb, byte in enumerate(row):
                if byte:
                    for bit in range(8):
                        if byte >> bit & 1:
                            px[xb * 8 + bit, y] = (255, 255, 255)
        off = addr - start
        my, mx = off // bpr, (off % bpr) * 8
        for dy in range(-3, 4):
            for dx in range(-3, 11):
                if 0 <= my + dy < rows and 0 <= mx + dx < bpr * 8:
                    px[mx + dx, my + dy] = (255, 0, 0)
        img.save(f"{prefix}_w{bpr}.png")
    print("fertig")


if __name__ == "__main__":
    main()
