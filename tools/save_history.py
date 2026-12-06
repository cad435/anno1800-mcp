"""Lieferhistorie der Handelsrouten aus einem Spielstand (nur lesend): je Insel, Route und Ware Menge und t/min.

Aufruf: python save_history.py <datei.a7s> [<Waren-GUID>]
Quelle: GameSessions/#1/SessionData/BinaryData → GameSessionManager/AreaInfo/#1/PassiveTrade/History/TradeRouteEntries.
Je Eintrag: RouteID, RouteName, ExecutionTime (ms Spielzeit), TradedGoods (GoodGuid, GoodAmount; + = abgeladen?).
"""
import collections
import struct
import sys

from savegame import FileDB, read_inner

sys.stdout.reconfigure(encoding="utf-8")


def session_blobs(db):
    stack = []
    for ev, nm, depth, val in db.walk():
        if ev == "open":
            stack.append(nm)
        elif ev == "close":
            stack.pop()
        elif nm == "BinaryData" and "/".join(stack).endswith("GameSessions/#1/SessionData"):
            yield val


def i32(v):
    return struct.unpack("<i", v)[0] if len(v) == 4 else struct.unpack("<q", v)[0]


def history(sdb):
    """Liefert je AreaInfo: (CityName, AreaID?, [Einträge])."""
    stack, area, entry, good, out = [], None, None, None, []
    for ev, nm, depth, val in sdb.walk():
        if ev == "open":
            stack.append(nm)
            p = "/".join(stack)
            if p == "GameSessionManager/AreaInfo/#1":
                area = {"city": None, "entries": [], "keys": {}}
            elif area is not None and p.endswith("TradeRouteEntries/#1/#1") and p.count("TradeRouteEntries") == 1:
                entry = {"goods": []}
            elif entry is not None and stack[-2:] == ["TradedGoods", "#1"]:
                good = {}
        elif ev == "close":
            p = "/".join(stack)
            if good is not None and stack[-2:] == ["TradedGoods", "#1"]:
                entry["goods"].append(good)
                good = None
            elif entry is not None and p.endswith("TradeRouteEntries/#1/#1"):
                area["entries"].append(entry)
                entry = None
            elif p == "GameSessionManager/AreaInfo/#1" and area is not None:
                out.append(area)
                area = None
            stack.pop()
        elif area is not None:
            if good is not None:
                good[nm] = i32(val)
            elif entry is not None:
                entry[nm] = val.decode("utf-16-le") if nm == "RouteName" else (i32(val) if len(val) in (4, 8) else val)
            elif nm == "CityName":
                area["city"] = val.decode("utf-16-le")
            elif len(stack) == 3 and len(val) in (4, 8):
                area["keys"][nm] = i32(val)
    return out


def main():
    path = sys.argv[1]
    want = int(sys.argv[2]) if len(sys.argv) > 2 else None
    db = FileDB(read_inner(path))
    for si, blob in enumerate(session_blobs(db)):
        for a in history(FileDB(blob)):
            if not a["entries"]:
                continue
            times = [e.get("ExecutionTime", 0) for e in a["entries"]]
            agg = collections.defaultdict(lambda: {"n": 0, "sum": 0, "t": []})
            for e in a["entries"]:
                for g in e["goods"]:
                    if want and g.get("GoodGuid") != want:
                        continue
                    k = (e.get("RouteID"), e.get("RouteName"), g.get("GoodGuid"))
                    agg[k]["n"] += 1
                    agg[k]["sum"] += g.get("GoodAmount", 0)
                    agg[k]["t"].append(e.get("ExecutionTime", 0))
            if not agg:
                continue
            print(f"== Session {si} {a['city']}  Einträge {len(a['entries'])}, Zeit {min(times) / 60000:.1f}–{max(times) / 60000:.1f} min  keys {a['keys']}")
            for (rid, rname, gg), v in sorted(agg.items(), key=lambda kv: -abs(kv[1]["sum"])):
                t = sorted(v["t"])
                span = (t[-1] - t[0]) / 60000 if len(t) > 1 else 0
                rate = (v["sum"] - (v["sum"] / v["n"])) / span if span > 0 else 0   # erste Lieferung zählt nicht in die Spanne
                gaps = [(b - a) / 60000 for a, b in zip(t, t[1:])]
                print(f"   Route {rid:>3} {rname!s:28s} Ware {gg:>8}: {v['n']:3d}× Summe {v['sum']:6d} t über {span:6.1f} min"
                      f" → {rate:6.2f} t/min, Abstand Ø {sum(gaps) / len(gaps) if gaps else 0:5.1f} min")


if __name__ == "__main__":
    main()
