"""Schneller lesender Speicherscan (numpy): alle Stellen, deren u64-Wert in einer Wertemenge liegt."""
import numpy as np

from memscan import regions


def scan_values(r, values, step=1 << 24):
    vals = np.array(sorted(set(values)), dtype=np.uint64)
    hits = []
    for rb, rs in regions(r):
        off = 0
        while off < rs:
            n = min(step, rs - off)
            try:
                d = r.read(rb + off, n)
            except OSError:
                break
            a = np.frombuffer(d, dtype=np.uint64, count=len(d) // 8)
            idx = np.nonzero(np.isin(a, vals))[0]
            for k in idx:
                hits.append((rb + off + int(k) * 8, int(a[k])))
            off += n
    return hits
