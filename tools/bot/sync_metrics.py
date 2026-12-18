"""Real-sync measurements (M0): joins the host's and a guest's drawn frames (bot command "drawn") by the host's ids and the
host's clock, and says how far the guest's screen is from the host's: animation phase, position, rotation, scale, flip, belt
card x, belt order, belt surface scroll. Pure functions, stdlib only; the scenario sync_measure_2p.py feeds it.

A frame is the dict DrawnProbe.Capture returns:
  {"role", "frame", "hostMs", "displayMs", "ents": [[id, kind, type, x, y, rotZ, sx, sy, flipX, animHash, normalizedTime, animSpeed]],
   "belt": {"cards": [[id, x, index, held]], "scroll", "period", "speed"} or None}
The guest's lawn shows the host's time displayMs (hostMs minus the interpolation delay), so each guest row is compared with the
host's rows interpolated to that time.
"""
import bisect
import math

E_ID, E_KIND, E_TYPE, E_X, E_Y, E_ROT, E_SX, E_SY, E_FLIP, E_HASH, E_NT, E_SPEED = range(12)
MOVING_UNITS_PER_S = 0.5   # a belt card moves when the host's copy of it travels faster than this


def percentile(values, q):
    """Nearest-rank percentile (q in 0..100); None for no values."""
    v = sorted(values)
    if not v:
        return None
    k = max(0, min(len(v) - 1, int(math.ceil(q / 100.0 * len(v))) - 1))
    return v[k]


def summary(values):
    return {"n": len(values), "median": percentile(values, 50), "p95": percentile(values, 95), "max": max(values) if values else None}


def circ(a, b, period):
    """Shortest distance between a and b on a circle of this period."""
    d = abs(a - b) % period
    return min(d, period - d)


def wrap(d, period):
    """d brought into (-period/2, period/2]."""
    d = math.fmod(d, period)
    if d > period / 2:
        d -= period
    elif d <= -period / 2:
        d += period
    return d


class Series:
    """One thing's samples over host time: lookup interpolates between the two around t."""

    def __init__(self):
        self.t = []
        self.v = []

    def add(self, t, v):
        if self.t and t <= self.t[-1]:
            return
        self.t.append(t)
        self.v.append(v)

    def around(self, t, max_gap=250.0):
        """(a, b, f): the samples around t and how far between them (0..1); None outside the recorded span or across a gap
        longer than max_gap ms (between two recording windows nothing is known)."""
        if not self.t or t < self.t[0] or t > self.t[-1]:
            return None
        i = bisect.bisect_left(self.t, t)
        if self.t[i] == t:
            return self.v[i], self.v[i], 0.0
        a, b = i - 1, i
        if self.t[b] - self.t[a] > max_gap:
            return None
        return self.v[a], self.v[b], (t - self.t[a]) / (self.t[b] - self.t[a])


def host_series(frames):
    """{id: Series of entity rows} and {id: Series of belt [x, index, held]} and the scroll Series."""
    ents, cards, scroll = {}, {}, Series()
    period = None
    for f in sorted(frames, key=lambda f: f["hostMs"]):
        t = f["hostMs"]
        for r in f.get("ents") or []:
            if len(r) >= 12:
                ents.setdefault(r[E_ID], Series()).add(t, r)
        b = f.get("belt")
        if b:
            for c in b.get("cards") or []:
                cards.setdefault(c[0], Series()).add(t, c)
            if b.get("scroll") is not None:
                scroll.add(t, b["scroll"])
                period = b.get("period") or period
    return ents, cards, scroll, period


def lerp(a, b, f):
    return a + (b - a) * f


def circ_lerp(a, b, f, period):
    return a + wrap(b - a, period) * f


def _nearest(a, b, f):
    return a if f < 0.5 else b


def entity_errors(host_frames, guest_frames):
    """Per kind: lists of errors, guest vs host at the host time the guest shows."""
    ents, _, _, _ = host_series(host_frames)
    out = {}

    def put(kind, key, v):
        out.setdefault(kind, {}).setdefault(key, []).append(v)

    for g in guest_frames:
        d = g["displayMs"]
        for r in g.get("ents") or []:
            if len(r) < 12 or r[E_ID] not in ents:
                continue
            at = ents[r[E_ID]].around(d)
            if at is None:
                put(r[E_KIND], "unmatched", 1)
                continue
            a, b, f = at
            kind = r[E_KIND]
            hx, hy = lerp(a[E_X], b[E_X], f), lerp(a[E_Y], b[E_Y], f)
            put(kind, "pos", math.hypot(r[E_X] - hx, r[E_Y] - hy))
            put(kind, "rot", circ(r[E_ROT], circ_lerp(a[E_ROT], b[E_ROT], f, 360.0), 360.0))
            put(kind, "scale", max(abs(r[E_SX] - lerp(a[E_SX], b[E_SX], f)), abs(r[E_SY] - lerp(a[E_SY], b[E_SY], f))))
            put(kind, "flip", 0.0 if bool(r[E_FLIP]) == bool(_nearest(a, b, f)[E_FLIP]) else 1.0)
            if r[E_HASH] and a[E_HASH] and b[E_HASH]:
                near = _nearest(a, b, f)
                if r[E_HASH] == near[E_HASH]:
                    nt = lerp(a[E_NT], b[E_NT], f) if a[E_HASH] == b[E_HASH] else near[E_NT]
                    put(kind, "phase", circ(r[E_NT], nt, 1.0))
                    put(kind, "stateSame", 1.0)
                else:
                    put(kind, "stateSame", 0.0)
    return out


def belt_errors(host_frames, guest_frames):
    """Belt card x error while the host's card moves and at rest, slot-order mismatches, cards on one side only, scroll error."""
    _, hcards, hscroll, period = host_series(host_frames)
    moving, rest, orders, ordered_frames = [], [], 0, 0
    scroll_err = []
    host_by_time = sorted(((f["hostMs"], f) for f in host_frames if f.get("belt")), key=lambda t: t[0])
    times = [t for t, _ in host_by_time]
    guest_ids, host_ids = set(), set()
    guest_seen = {}   # card id -> the display times it was drawn at
    for g in guest_frames:
        b = g.get("belt")
        if not b:
            continue
        d = g["displayMs"]
        gcards = [c for c in b.get("cards") or [] if c[0]]
        for c in gcards:
            guest_ids.add(c[0])
            guest_seen.setdefault(c[0], []).append(d)
            at = hcards.get(c[0]).around(d) if c[0] in hcards else None
            if at is None:
                continue
            a, bb, f = at
            err = abs(c[1] - lerp(a[1], bb[1], f))
            dt = None
            ser = hcards[c[0]]
            i = bisect.bisect_left(ser.t, d)
            lo, hi = max(0, i - 1), min(len(ser.t) - 1, i)
            if hi > lo:
                dt = abs(ser.v[hi][1] - ser.v[lo][1]) / ((ser.t[hi] - ser.t[lo]) / 1000.0)
            (moving if dt is not None and dt > MOVING_UNITS_PER_S else rest).append(err)
        # order: the host frame nearest this display time
        if times and times[0] <= d <= times[-1]:
            k = bisect.bisect_left(times, d)
            k = k if k == 0 or abs(times[k] - d) < abs(times[k - 1] - d) else k - 1
            hb = host_by_time[k][1]["belt"]
            hord = [c[0] for c in sorted((c for c in hb.get("cards") or [] if c[0]), key=lambda c: c[2])]
            gord = [c[0] for c in sorted(gcards, key=lambda c: c[2])]
            common = set(hord) & set(gord)
            ordered_frames += 1
            if [i for i in hord if i in common] != [i for i in gord if i in common]:
                orders += 1
        if b.get("scroll") is not None and hscroll.t and b.get("period"):
            at = hscroll.around(d)
            if at is not None:
                a, bb, f = at
                p = b["period"]
                scroll_err.append(abs(wrap(b["scroll"] - circ_lerp(a, bb, f, p), p)))
    for f in host_frames:
        for c in (f.get("belt") or {}).get("cards") or []:
            if c[0]:
                host_ids.add(c[0])
    # a card that exists on one side only, away from the edges of the recording (where the delay hides it)
    g_times = [g["displayMs"] for g in guest_frames if g.get("belt")]
    lo, hi = (min(g_times), max(g_times)) if g_times else (0, 0)
    edge = 400
    # a guest-only card counts only when it was drawn inside the host's recording, away from its edges (same rule as below)
    h_times = [f["hostMs"] for f in host_frames if f.get("belt")]
    h_lo, h_hi = (min(h_times), max(h_times)) if h_times else (0, 0)
    only_guest = {i for i in guest_ids - host_ids if min(guest_seen[i]) > h_lo + edge and max(guest_seen[i]) < h_hi - edge}
    only_host = set()
    for i in host_ids - guest_ids:
        ser = hcards[i]
        if ser.t and ser.t[0] > lo + edge and ser.t[-1] < hi - edge:
            only_host.add(i)
    return {"moving": moving, "rest": rest, "joinedCards": len(moving) + len(rest), "orderMismatchFrames": orders, "orderFrames": ordered_frames, "scroll": scroll_err,
            "onlyGuest": sorted(only_guest), "onlyHost": sorted(only_host)}


def analyze(host_frames, guest_frames):
    """The metrics dict the scenario prints and writes."""
    ents = entity_errors(host_frames, guest_frames)
    kinds = {}
    for kind, d in ents.items():
        row = {k: summary(d.get(k, [])) for k in ("pos", "rot", "scale", "phase")}
        row["flipMismatchRate"] = (sum(d.get("flip", [])) / len(d["flip"])) if d.get("flip") else None
        row["stateSameRate"] = (sum(d.get("stateSame", [])) / len(d["stateSame"])) if d.get("stateSame") else None
        row["unmatched"] = len(d.get("unmatched", []))
        kinds[kind] = row
    be = belt_errors(host_frames, guest_frames)
    return {
        "hostFrames": len(host_frames), "guestFrames": len(guest_frames),
        # guest frames whose clock had no host sample (or a build that does not say): their displayMs cannot be joined
        "guestUnsynced": sum(1 for g in guest_frames if g.get("clockSynced") is not True),
        "joinedEntityRows": sum(len(d.get("pos", [])) for d in ents.values()),
        "kinds": kinds,
        "belt": {"joinedCards": be["joinedCards"], "movingDx": summary(be["moving"]), "restDx": summary(be["rest"]), "scrollErr": summary(be["scroll"]),
                 "orderMismatchFrames": be["orderMismatchFrames"], "orderFrames": be["orderFrames"],
                 "onlyGuest": be["onlyGuest"], "onlyHost": be["onlyHost"]},
    }


def belt_problems(metrics, max_p95=2.0):
    """What --assert-belt fails on: a moving-card p95 |dx| over max_p95 or any order mismatch (or a one-sided card)."""
    b = metrics["belt"]
    bad = []
    if metrics.get("guestUnsynced"):
        bad.append(f"the guest's clock had no host sample in {metrics['guestUnsynced']} frame(s): the two recordings cannot be joined")
    for name, n in (("moving cards", b["movingDx"]["n"]), ("cards at rest", b["restDx"]["n"]), ("order frames", b["orderFrames"])):
        if not n:
            bad.append(f"no joined samples for {name}: nothing was compared")
    p95 = b["movingDx"]["p95"]
    if p95 is not None and p95 > max_p95:
        bad.append(f"belt p95 |dx| while moving {p95:.2f} > {max_p95}")
    rest = b["restDx"]["p95"]
    if rest is not None and rest > max_p95:
        bad.append(f"belt p95 |dx| at rest {rest:.2f} > {max_p95}")
    if b["orderMismatchFrames"]:
        bad.append(f"belt order differs in {b['orderMismatchFrames']} of {b['orderFrames']} frames")
    if b["onlyGuest"] or b["onlyHost"]:
        bad.append(f"belt cards on one side only: guest {b['onlyGuest']} host {b['onlyHost']}")
    return bad


ANIM_PHASE_P95 = 0.04    # cycles: the animation phase tolerance of real sync M2
BULLET_POS_P95 = 0.1     # units: a bullet drawn on the same delayed clock as everything else


def anim_problems(metrics, max_phase_p95=ANIM_PHASE_P95, max_bullet_pos_p95=BULLET_POS_P95):
    """What --assert-anim fails on: plant, zombie or mower animation phase p95 over max_phase_p95 cycles, a bullet position p95
    over max_bullet_pos_p95 units, a kind nothing was compared for (a mower is optional: a level may have none), or a guest clock
    that never synced."""
    bad = []
    kinds = metrics.get("kinds") or {}
    if metrics.get("guestUnsynced"):
        bad.append(f"the guest's clock had no host sample in {metrics['guestUnsynced']} frame(s): the two recordings cannot be joined")
    for kind in ("Plant", "Zombie", "Mower"):
        phase = (kinds.get(kind) or {}).get("phase") or {"n": 0}
        if not phase.get("n"):
            if kind != "Mower":
                bad.append(f"{kind}: no joined animation samples: nothing was compared")
            continue
        if phase["p95"] > max_phase_p95:
            bad.append(f"{kind} animation phase p95 {phase['p95']:.3f} > {max_phase_p95} cycles")
    pos = (kinds.get("Bullet") or {}).get("pos") or {"n": 0}
    if not pos.get("n"):
        bad.append("Bullet: no joined position samples: nothing was compared")
    elif pos["p95"] > max_bullet_pos_p95:
        bad.append(f"Bullet position p95 {pos['p95']:.3f} > {max_bullet_pos_p95} units")
    return bad


def format_report(m):
    def f(s):
        return "-" if not s or s.get("n", 0) == 0 or s["median"] is None else f"med {s['median']:.3f} p95 {s['p95']:.3f} (n={s['n']})"
    lines = [f"frames: host {m['hostFrames']}, guest {m['guestFrames']}; guest frames without a synced clock {m.get('guestUnsynced', '?')}",
             f"joined: {m.get('joinedEntityRows', '?')} entity rows, {m['belt']['joinedCards']} belt card samples, {m['belt']['orderFrames']} belt order frames, {m['belt']['scrollErr']['n']} scroll samples"]
    for kind, r in sorted(m["kinds"].items()):
        lines.append(f"  {kind}: pos {f(r.get('pos'))}; rot {f(r.get('rot'))}; scale {f(r.get('scale'))}; "
                     f"anim phase {f(r.get('phase'))} (cycles); same state {r['stateSameRate']}; flip mismatch {r['flipMismatchRate']}; unmatched {r['unmatched']}")
    b = m["belt"]
    lines.append(f"  belt card |dx| moving: {f(b['movingDx'])}; at rest: {f(b['restDx'])}; surface scroll: {f(b['scrollErr'])}")
    lines.append(f"  belt order mismatches: {b['orderMismatchFrames']} of {b['orderFrames']} frames; cards on one side only: guest {b['onlyGuest']} host {b['onlyHost']}")
    return "\n".join(lines)
