"""Spricht mit der Proxy-DLL im Spiel über \\\\.\\pipe\\anno1800mcp.

Aufruf: python pipe_call.py ping | ptr <hexaddr> | read <hexaddr> <len> [--floats]
"""
import struct
import sys

PIPE = r"\\.\pipe\anno1800mcp"


def call(line: str, retries: int = 50) -> str:
    # Die DLL hat nur eine Pipe-Instanz und baut sie nach jeder Verbindung neu auf → kurz warten und erneut versuchen.
    import time
    for attempt in range(retries):
        try:
            with open(PIPE, "r+b", buffering=0) as p:
                p.write(line.encode())
                return p.read(1 << 20).decode(errors="replace")
        except (FileNotFoundError, PermissionError, OSError):
            if attempt == retries - 1:
                raise
            time.sleep(0.05)


if __name__ == "__main__":
    reply = call(" ".join(a for a in sys.argv[1:] if not a.startswith("--")))
    if "--floats" in sys.argv and reply.startswith("ok "):
        data = bytes.fromhex(reply[3:])
        for off in range(0, len(data) - 3, 4):
            f, = struct.unpack_from("<f", data, off)
            n, = struct.unpack_from("<I", data, off)
            print(f"+{off:03x}  {n:08x}  {f:.4f}" if 1e-3 < abs(f) < 1e6 else f"+{off:03x}  {n:08x}")
    else:
        print(reply[:2000])
