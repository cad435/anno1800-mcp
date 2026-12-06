"""Nur-Lese-Zugriff auf den Speicher von Anno1800.exe (ReadProcessMemory). Keine Schreibzugriffe.

Aufruf: python memread.py <hexadresse> [bytes] [--deref]
  --deref: erst 8 Byte an der Adresse als Zeiger lesen und dann dort dumpen.
Ausgabe: Hexdump mit float/int-Deutung je 4 Byte.
"""
import ctypes
import ctypes.wintypes as wt
import struct
import subprocess
import sys

PROCESS_VM_READ = 0x0010
PROCESS_QUERY_INFORMATION = 0x0400
k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.OpenProcess.restype = wt.HANDLE
k32.ReadProcessMemory.argtypes = [wt.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.POINTER(ctypes.c_size_t)]


def find_pid(name="Anno1800.exe"):
    out = subprocess.run(["tasklist", "/FI", f"IMAGENAME eq {name}", "/FO", "CSV", "/NH"], capture_output=True, text=True).stdout
    for line in out.splitlines():
        parts = [p.strip('"') for p in line.split('","')]
        if parts and parts[0].lower() == name.lower():
            return int(parts[1])
    raise SystemExit("Anno1800.exe läuft nicht")


def lower_own_priority():
    """Eigene Python-Prozesspriorität auf 'Niedrig' setzen, damit Speicherscans das Spiel nicht ausbremsen."""
    IDLE_PRIORITY_CLASS = 0x00000040
    k32.GetCurrentProcess.restype = wt.HANDLE
    k32.SetPriorityClass.argtypes = [wt.HANDLE, wt.DWORD]
    k32.GetPriorityClass.argtypes = [wt.HANDLE]
    k32.SetPriorityClass(k32.GetCurrentProcess(), IDLE_PRIORITY_CLASS)


class Reader:
    def __init__(self):
        lower_own_priority()
        self.h = k32.OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, False, find_pid())
        if not self.h:
            raise SystemExit(f"OpenProcess fehlgeschlagen: {ctypes.get_last_error()}")

    def read(self, addr, n):
        buf = ctypes.create_string_buffer(n)
        got = ctypes.c_size_t()
        if not k32.ReadProcessMemory(self.h, ctypes.c_void_p(addr), buf, n, ctypes.byref(got)):
            raise OSError(f"ReadProcessMemory 0x{addr:x} fehlgeschlagen: {ctypes.get_last_error()}")
        return buf.raw[: got.value]

    def ptr(self, addr):
        return struct.unpack("<Q", self.read(addr, 8))[0]


def dump(data, base):
    for off in range(0, len(data), 16):
        chunk = data[off:off + 16]
        hx = " ".join(f"{b:02x}" for b in chunk)
        interp = []
        for i in range(0, len(chunk) - 3, 4):
            f = struct.unpack("<f", chunk[i:i + 4])[0]
            n = struct.unpack("<I", chunk[i:i + 4])[0]
            interp.append(f"{f:.3f}" if 0.001 < abs(f) < 1e6 else f"#{n}")
        print(f"+{off:03x} {base + off:016x}  {hx:<47}  {' '.join(interp)}")


if __name__ == "__main__":
    r = Reader()
    addr = int(sys.argv[1], 16)
    n = int(sys.argv[2]) if len(sys.argv) > 2 and not sys.argv[2].startswith("--") else 0x80
    if "--deref" in sys.argv:
        addr = r.ptr(addr)
        print(f"-> Zeiger 0x{addr:x}")
    dump(r.read(addr, n), addr)
