"""Compare bullet and zombie motion between two anim-trace files (host P1, friend P2).

  py -I tools/bot/motion_compare.py <trace-P1.tsv> <trace-P2.tsv>

Per kind: the friend's position error against the host's position at the same host time (interpolated), the error in
the first 100 ms of a bullet's life on the friend (the shot leaving the mouth), and stutter: frames where the friend's
per-frame step differs from the host's by more than half a step (a stop or a jump).
"""
import bisect
import collections
import csv
import sys


def load(path, kind):
    d = collections.defaultdict(list)
    for r in csv.reader(open(path, encoding="utf-8"), delimiter="\t"):
        if len(r) > 8 and r[3] == kind and r[7] and r[8]:
            d[int(r[2])].append((float(r[0]), float(r[7]), float(r[8])))
    return d


def at(seq, t):
    ts = [s[0] for s in seq]
    i = bisect.bisect_left(ts, t)
    if i <= 0 or i >= len(seq):
        return None
    (t0, x0, y0), (t1, x1, y1) = seq[i - 1], seq[i]
    f = (t - t0) / (t1 - t0) if t1 > t0 else 0
    return x0 + (x1 - x0) * f, y0 + (y1 - y0) * f


def pct(v, p):
    v = sorted(v)
    return v[min(len(v) - 1, int(len(v) * p))] if v else float("nan")


def stalls(fs, hs):
    """Friend frames in a bullet's first 150 ms where it stood still while the host's moved (the pea stuck at the mouth)."""
    n = tot = 0
    born = fs[0][0]
    for i in range(1, len(fs)):
        (t0, x0, _), (t1, x1, _) = fs[i - 1], fs[i]
        if t1 - born > 150:
            break
        p0, p1 = at(hs, t0), at(hs, t1)
        if p0 is None or p1 is None or abs(p1[0] - p0[0]) < 1e-3:
            continue
        tot += 1
        if abs(x1 - x0) < 1e-4:
            n += 1
    return n, tot


def best_lag(h, f):
    """The display delay that fits the friend best (it shows bullets behind the host on purpose, by its latency)."""
    best = (1e9, 0)
    for lag in range(0, 160, 5):
        e = []
        for pid, fs in f.items():
            hs = h.get(pid)
            if not hs:
                continue
            for (t, x, y) in fs[3:]:
                p = at(hs, t - lag)
                if p:
                    e.append(abs(x - p[0]))
        if e:
            best = min(best, (pct(e, .5), lag))
    return best[1]


def main(argv=None):
    a = argv or sys.argv[1:]
    for kind in ("bullet", "zombie"):
        h, f = load(a[0], kind), load(a[1], kind)
        if kind == "bullet":
            lag = best_lag(h, f)
            st = [stalls(fs, h[pid]) for pid, fs in f.items() if pid in h and len(fs) > 2]
            print(f"bullet: friend shows bullets {lag} ms behind the host; stuck frames in the first 150 ms: {sum(s[0] for s in st)}/{sum(s[1] for s in st)}")
        err, early, stutter, steps = [], [], 0, 0
        for pid, fs in f.items():
            hs = h.get(pid)
            if not hs or len(fs) < 3:
                continue
            born = fs[0][0]
            for (t, x, y) in fs:
                p = at(hs, t)
                if p is None:
                    continue
                e = ((x - p[0]) ** 2 + (y - p[1]) ** 2) ** 0.5
                err.append(e)
                if t - born <= 100:
                    early.append(e)
            for i in range(2, len(fs)):
                (t0, x0, _), (t1, x1, _), (t2, x2, _) = fs[i - 2], fs[i - 1], fs[i]
                if t1 <= t0 or t2 <= t1:
                    continue
                v1, v2 = (x1 - x0) / (t1 - t0), (x2 - x1) / (t2 - t1)
                steps += 1
                if abs(v2 - v1) > 0.5 * max(abs(v1), abs(v2), 1e-6) and max(abs(v1), abs(v2)) > 1e-4:
                    stutter += 1
        print(f"{kind}: {len(f)} on the friend; position error vs host at the same time: median {pct(err, .5):.3f} p90 {pct(err, .9):.3f} max {max(err) if err else float('nan'):.3f}")
        if kind == "bullet":
            print(f"         first 100 ms of a pea's life: median {pct(early, .5):.3f} p90 {pct(early, .9):.3f}")
        print(f"         stutter (speed change > 50 % between frames): {stutter}/{steps} frames ({100 * stutter / max(1, steps):.1f} %)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
