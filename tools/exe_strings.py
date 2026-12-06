"""Sucht ASCII- und UTF-16LE-Strings in einer Binärdatei nach Regex. Aufruf: python exe_strings.py <datei> <regex> [minlen]"""
import mmap
import re
import sys


def main():
    path, pattern = sys.argv[1], re.compile(sys.argv[2].encode(), re.IGNORECASE)
    minlen = int(sys.argv[3]) if len(sys.argv) > 3 else 4
    ascii_re = re.compile(rb"[\x20-\x7e]{%d,}" % minlen)
    utf16_re = re.compile(rb"(?:[\x20-\x7e]\x00){%d,}" % minlen)
    seen = set()
    with open(path, "rb") as f, mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ) as m:
        for kind, rx in (("A", ascii_re), ("W", utf16_re)):
            for hit in rx.finditer(m):
                s = hit.group()
                if kind == "W":
                    s = s.decode("utf-16le").encode()
                if pattern.search(s) and (kind, s) not in seen:
                    seen.add((kind, s))
                    print(f"{kind} 0x{hit.start():09x}  {s.decode(errors='replace')[:200]}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
