"""Alle Objekte mit einer Kennung (erstes Qword = Exe+RVA) über die Hook-DLL aufzählen und anzeigen (nur lesend).

Aufruf: python dll_objects.py <rva_hex> [<bytes_hex>=0x90] [<max>=10]
Die DLL schreibt objects.bin (AOBJ, n, je 36 Byte: u64 OID-Feld, u64 Adresse, 20 Byte); danach Dump je Objekt mit
Deutung (Exe-Zeiger, int-Paare, Text wenn UTF-16).
"""
import os
import struct
import sys

from find_owner import exe_info
from pipe_call import call

BRIDGE = os.path.join(os.environ["USERPROFILE"], "Documents", "Anno 1800", "mcp-bridge", "objects.bin")


def read(addr, n):
    reply = call(f"read {addr:x} {n}")
    if not reply.startswith("ok "):
        raise OSError(reply)
    return bytes.fromhex(reply[3:].strip())


def main():
    rva = int(sys.argv[1], 16)
    size = int(sys.argv[2], 16) if len(sys.argv) > 2 else 0x90
    limit = int(sys.argv[3]) if len(sys.argv) > 3 else 10
    base, exe_size = exe_info()
    reply = call(f"objects {rva:x}")
    print("DLL:", reply.strip()[:120])
    with open(BRIDGE, "rb") as f:
        assert f.read(4) == b"AOBJ"
        n, = struct.unpack("<I", f.read(4))
        addrs = []
        for _ in range(n):
            _oid, addr = struct.unpack("<QQ", f.read(16))
            f.read(20)
            addrs.append(addr)
    print(n, "Objekte")
    for a in addrs[:limit]:
        d = read(a, size)
        print(f"== {a:#x}")
        for k in range(0, size, 8):
            q, = struct.unpack_from("<Q", d, k)
            lo, hi = struct.unpack_from("<ii", d, k)
            tag = f" Exe+{q - base:#x}" if base <= q < base + exe_size else ""
            print(f"   +{k:#04x}: {q:#018x} ({lo}, {hi}){tag}")


if __name__ == "__main__":
    main()
