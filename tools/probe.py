"""Führt mehrere Lua-Schnipsel nacheinander über lua_eval aus. Aufruf: python probe.py <datei.lua>
Schnipsel in der Datei werden durch Zeilen '-- ##' getrennt; der Text danach dient als Titel."""
import json
import sys

from mcp_call import rpc


def main():
    src = open(sys.argv[1], encoding="utf-8").read()
    blocks, title, cur = [], None, []
    for line in src.splitlines():
        if line.startswith("-- ##"):
            if cur:
                blocks.append((title, "\n".join(cur)))
            title, cur = line[5:].strip(), []
        else:
            cur.append(line)
    if cur:
        blocks.append((title, "\n".join(cur)))

    width = int(sys.argv[2]) if len(sys.argv) > 2 else 1500
    for i, (t, code) in enumerate(blocks):
        res = rpc("tools/call", {"name": "lua_eval", "arguments": {"code": code, "timeoutSeconds": 10}}, rid=i + 10)
        text = res["result"]["content"][0]["text"]
        try:
            j = json.loads(text)
            out = json.dumps(j.get("result"), ensure_ascii=False) if j.get("ok") else "ERROR: " + str(j.get("error"))
        except Exception:
            out = text
        print(f"### {t or i}\n{out[:width]}\n")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
