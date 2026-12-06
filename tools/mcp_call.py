"""Minimaler MCP-HTTP-Client zum Testen: python mcp_call.py <tool> ['{"arg": 1}']  (ohne Tool: tools/list)."""
import json
import sys
import urllib.request

URL = "http://127.0.0.1:41800/mcp"


def rpc(method, params=None, rid=1):
    body = {"jsonrpc": "2.0", "id": rid, "method": method}
    if params is not None:
        body["params"] = params
    req = urllib.request.Request(URL, data=json.dumps(body).encode(), method="POST", headers={
        "Content-Type": "application/json",
        "Accept": "application/json, text/event-stream",
    })
    with urllib.request.urlopen(req, timeout=30) as r:
        raw = r.read().decode("utf-8")
    for line in raw.splitlines():  # SSE oder reines JSON
        if line.startswith("data:"):
            return json.loads(line[5:])
    return json.loads(raw)


def main():
    if len(sys.argv) < 2:
        for t in rpc("tools/list")["result"]["tools"]:
            print(f"{t['name']:22} {t.get('description', '')[:90]}")
        return
    args = json.loads(sys.argv[2]) if len(sys.argv) > 2 else {}
    res = rpc("tools/call", {"name": sys.argv[1], "arguments": args})
    if "error" in res:
        print("ERROR:", res["error"])
        return
    for c in res["result"]["content"]:
        print(c.get("text", c))
    if res["result"].get("isError"):
        print("(isError)")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
