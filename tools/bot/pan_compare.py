"""Opening camera pan (2026-12-10): comparing the two copies' camera x and marks (probe `ending marks`)."""

MARKS = ("pan_hold", "pan_release", "pan_move_hold", "pan_move_release", "pan_move", "pan_end")
STEP_MS = 40


def missing(marks):
    return [k for k in MARKS if k not in marks]


def x_at(trace, t):
    """The camera x at wall time t (ms), from (ms, x) samples; held at the ends."""
    if not trace:
        raise ValueError("empty trace")
    if t <= trace[0][0]:
        return trace[0][1]
    if t >= trace[-1][0]:
        return trace[-1][1]
    lo, hi = 0, len(trace) - 1
    while hi - lo > 1:
        mid = (lo + hi) // 2
        if trace[mid][0] <= t:
            lo = mid
        else:
            hi = mid
    (t0, x0), (t1, x1) = trace[lo], trace[hi]
    return x0 if t1 == t0 else x0 + (x1 - x0) * (t - t0) / (t1 - t0)


def tolerance(travel):
    """How far apart the two cameras may be at the same moment: 4 % of the pan's travel, never under 0.15."""
    return max(0.15, 0.04 * abs(travel))


def compare(a, b, move_a, move_b, end_a, end_b):
    """Samples the two traces every 40 ms where both are moving; returns the largest difference and the pans' travel."""
    lo, hi = max(move_a, move_b), min(end_a, end_b)
    diffs = []
    t = lo
    while t < hi:
        diffs.append(abs(x_at(a, t) - x_at(b, t)))
        t += STEP_MS
    return {
        "samples": len(diffs),
        "max_diff": max(diffs) if diffs else 0.0,
        "travel_a": abs(x_at(a, end_a) - x_at(a, move_a - 1)),
        "travel_b": abs(x_at(b, end_b) - x_at(b, move_b - 1)),
    }
