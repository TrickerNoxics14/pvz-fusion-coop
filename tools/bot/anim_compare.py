"""Compare two anim-trace files (host P1, friend P2) frame by frame, per plant.

  py -I tools/bot/anim_compare.py <trace-P1.tsv> <trace-P2.tsv> [--delay-ms 100]

For each plant id: how many times each copy entered each Animator state (a shot = an entry into the shoot state), how
often the friend's clip jumped (normalized time went backwards, or forward by more than a frame's worth, inside one
state), how many Play calls and triggers the mirror made on the friend, and the share of friend frames whose state
equals the host's state at the same host time (minus the display delay). Prints a table and returns the numbers.
"""
import argparse
import bisect
import collections
import csv
import sys


def load(path):
    frames = collections.defaultdict(list)   # id -> [(t, hash, nt, transition)]
    events = collections.defaultdict(list)   # id -> [(t, text)]
    with open(path, encoding="utf-8") as f:
        r = csv.reader(f, delimiter="\t")
        next(r)
        for row in r:
            if len(row) < 10:
                continue
            t, _frame, pid, kind = float(row[0]), row[1], int(row[2]), row[3]
            if kind == "event":
                events[pid].append((t, row[9]))
            elif kind == "plant":
                frames[pid].append((t, int(row[4]), float(row[5]), row[9] == "transition"))
    return frames, events


def entries(seq):
    """Number of entries into each state hash, and the in-state jumps (time going back or skipping ahead)."""
    count = collections.Counter()
    jumps = 0
    prev = None
    for t, h, nt, _tr in seq:
        if prev is None or prev[1] != h:
            count[h] += 1
        else:
            dt = (t - prev[0]) / 1000.0
            d = nt - prev[2]
            if d < -0.02 or d > max(0.25, dt * 4):   # backwards, or a skip far beyond normal play speed
                jumps += 1
        prev = (t, h, nt)
    return count, jumps


def state_at(seq, times, t):
    i = bisect.bisect_right(times, t) - 1
    return seq[i][1] if i >= 0 else None


def compare(p1, p2, delay_ms=100.0):
    f1, e1 = load(p1)
    f2, e2 = load(p2)
    out = []
    for pid in sorted(set(f1) & set(f2)):
        s1, s2 = f1[pid], f2[pid]
        c1, j1 = entries(s1)
        c2, j2 = entries(s2)
        times1 = [x[0] for x in s1]
        same = sum(1 for t, h, _nt, _tr in s2 if state_at(s1, times1, t - delay_ms) == h)
        plays = sum(1 for _t, txt in e2.get(pid, []) if txt.startswith("play"))
        trig2 = sum(1 for _t, txt in e2.get(pid, []) if txt.startswith("trigger"))
        trig1 = sum(1 for _t, txt in e1.get(pid, []) if txt.startswith("host Trigger"))
        secs = (s2[-1][0] - s2[0][0]) / 1000.0 if len(s2) > 1 else 0
        out.append({
            "id": pid, "frames": (len(s1), len(s2)), "seconds": round(secs, 1),
            "host_entries": dict(c1), "friend_entries": dict(c2),
            "host_jumps": j1, "friend_jumps": j2,
            "host_triggers": trig1, "friend_triggers": trig2, "friend_plays": plays,
            "same_state": round(same / max(1, len(s2)), 3),
        })
    return out


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("p1"); ap.add_argument("p2")
    ap.add_argument("--delay-ms", type=float, default=100.0)
    a = ap.parse_args(argv)
    rows = compare(a.p1, a.p2, a.delay_ms)
    for r in rows:
        print(f"id {r['id']:>4}  {r['seconds']:>5}s  same {r['same_state']:.3f}  jumps host {r['host_jumps']:>3} friend {r['friend_jumps']:>3}  "
              f"triggers host {r['host_triggers']:>3} friend {r['friend_triggers']:>3}  plays {r['friend_plays']:>3}")
        print(f"         entries host {r['host_entries']}")
        print(f"         entries frnd {r['friend_entries']}")
    if rows:
        n = len(rows)
        print(f"ALL {n} plants: same state {sum(r['same_state'] for r in rows) / n:.3f}, friend jumps {sum(r['friend_jumps'] for r in rows)}, "
              f"host jumps {sum(r['host_jumps'] for r in rows)}, friend plays {sum(r['friend_plays'] for r in rows)}, "
              f"triggers host {sum(r['host_triggers'] for r in rows)} friend {sum(r['friend_triggers'] for r in rows)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
