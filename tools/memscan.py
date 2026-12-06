"""Durchsucht den beschreibbaren Privatspeicher von Anno1800.exe nach einem 8-Byte-Wert (nur lesend).

Aufruf: python memscan.py <hexwert> [max_treffer]
Gibt Trefferadressen (8-Byte-ausgerichtet) aus.
"""
import ctypes
import ctypes.wintypes as wt
import struct
import sys

from memread import Reader, k32

MEM_COMMIT, MEM_PRIVATE = 0x1000, 0x20000
PAGE_RW = {0x04, 0x40}  # PAGE_READWRITE, PAGE_EXECUTE_READWRITE


class MBI(ctypes.Structure):
    _fields_ = [("BaseAddress", ctypes.c_void_p), ("AllocationBase", ctypes.c_void_p), ("AllocationProtect", wt.DWORD),
                ("PartitionId", wt.WORD), ("RegionSize", ctypes.c_size_t), ("State", wt.DWORD), ("Protect", wt.DWORD),
                ("Type", wt.DWORD)]


k32.VirtualQueryEx.argtypes = [wt.HANDLE, ctypes.c_void_p, ctypes.POINTER(MBI), ctypes.c_size_t]
k32.VirtualQueryEx.restype = ctypes.c_size_t


def regions(r):
    addr = 0
    mbi = MBI()
    while k32.VirtualQueryEx(r.h, ctypes.c_void_p(addr), ctypes.byref(mbi), ctypes.sizeof(mbi)):
        base = mbi.BaseAddress or 0
        if mbi.State == MEM_COMMIT and mbi.Type == MEM_PRIVATE and (mbi.Protect & 0xFF) in PAGE_RW:
            yield base, mbi.RegionSize
        addr = base + mbi.RegionSize
        if addr >= 0x7FFFFFFFFFFF:
            break


def scan(r, value, limit=50, chunk=1 << 24):
    needle = struct.pack("<Q", value)
    hits, total = [], 0
    for base, size in regions(r):
        off = 0
        while off < size:
            n = min(chunk, size - off)
            try:
                data = r.read(base + off, n)
            except OSError:
                break
            total += len(data)
            i = data.find(needle)
            while i != -1:
                if i % 8 == 0:
                    hits.append(base + off + i)
                    if len(hits) >= limit:
                        return hits, total
                i = data.find(needle, i + 1)
            off += n
    return hits, total


if __name__ == "__main__":
    r = Reader()
    hits, total = scan(r, int(sys.argv[1], 16), int(sys.argv[2]) if len(sys.argv) > 2 else 50)
    print(f"{total / 1e9:.2f} GB durchsucht, {len(hits)} Treffer")
    for h in hits:
        print(f"0x{h:x}")
