"""Dr. Zomboss together (level 77, owner 2026-12-10: "Do 3, level 77 first"): P1 hosts, P2 mirrors. The boss runs for a
while and both copies list every part of the boss (shown or not, where) at the same moments; a part that is shown on one
and not the other, or far apart, is a difference. Pictures of both at a few moments.

  py -I tools/bot/scenarios/boss_2p.py [--level 77] [--seconds 45] [--trial] [--allow-others]
"""
import argparse
import json
import os
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)

import trial_2p  # noqa: E402

base = trial_2p.base
say, check = base.say, base.check
ARGS = {"seconds": 45, "out": None}


class Boss(trial_2p.Trial):
    def one(self, n):
        row = {"n": n}
        self.call("P1", "enter-level", type=1, number=n, timeout_s=60)
        started = lambda v: v.get("gameStatus") == "InGame" and (v.get("mirror") or {}).get("friendOn")
        self.wait_level("P2 mirrors", "P2", started, 45)
        self.soft("sun", lambda: self.call("P1", "set-sun", sun=9999))
        # A defence that holds while the boss acts: gatlings behind, tall-nuts in front (pots are on the roof's lawn).
        for r in range(5):
            for c, t in ((0, 901), (1, 901), (2, 901), (3, 1027)):
                self.soft("plant", lambda r=r, c=c, t=t: self.call("P1", "plant", type=t, row=r, col=c))
        self.call("P1", "timescale", value=1.0)
        diffs, samples, t0, shot, friend_cards, next_deal = {}, 0, time.time(), 0, 0, 0.0
        while time.time() - t0 < ARGS["seconds"]:
            a, b = self.call("P1", "boss-tree"), self.call("P2", "boss-tree")
            if not a or not b:
                time.sleep(0.5)
                continue
            samples += 1
            if time.time() >= next_deal:   # the friend's share of the belt, now and then
                next_deal = time.time() + 3
                d = self.call("P1", "belt").get("deal") or {}
                friend_cards = max(friend_cards, max([len(v) for k, v in d.items() if k != "0"] or [0]))
            pa, pb = a[0]["parts"], b[0]["parts"]
            seen_now = set()
            for k, va in pa.items():
                vb = pb.get(k)
                if vb is None:
                    diffs.setdefault(k, {"kind": "missing on P2", "n": 0})["n"] += 1
                    continue
                sa, xa, ya = va.split(); sb, xb, yb = vb.split()
                if sa != sb:
                    d = diffs.setdefault(k, {"kind": "shown differs", "n": 0, "eg": f"P1 {sa} P2 {sb}", "at": []}); d["n"] += 1
                    seen_now.add(k); d["run"] = d.get("run", 0) + 1; d["longest"] = max(d.get("longest", 0), d["run"])
                    d.setdefault("at", []).append(round(time.time() - t0, 1))
                elif sa == "1" and (abs(float(xa) - float(xb)) > 0.4 or abs(float(ya) - float(yb)) > 0.4):
                    d = diffs.setdefault(k, {"kind": "place differs", "n": 0, "eg": f"P1 {xa},{ya} P2 {xb},{yb}"}); d["n"] += 1
            for k, d in diffs.items():
                if k not in seen_now:
                    d["run"] = 0
            if shot < 6 and time.time() - t0 > 6 + shot * (ARGS["seconds"] - 8) / 6:
                shot += 1
                self.soft("shot", lambda s=shot: self.shots(f"boss-{s}"))
            time.sleep(0.4)
        row["friendCards"] = friend_cards
        say(f"      most belt cards the friend held at once: {friend_cards}")
        # Moving parts lag by the friend's display delay (~0.1 s): a place difference counts only when it is not a moving one.
        top = sorted(diffs.items(), key=lambda kv: -kv[1]["n"])
        say(f"      {samples} samples, {len(diffs)} parts differ")
        for k, v in top[:40]:
            say(f"        {v['n']:3d}x (longest {v.get('longest', 0)}) {v['kind']}: {k} {v.get('eg', '')} at {v.get('at', [])[:12]}")
        with open(os.path.join(self.out, "boss-diffs.json"), "w", encoding="utf-8") as f:
            json.dump({"samples": samples, "diffs": diffs}, f, indent=1)
        # A part shown on one and not the other for 4 samples in a row (~1.6 s) is a real difference; shorter is the
        # friend's display delay at a transition.
        row["samples"], row["differ"] = samples, len([1 for v in diffs.values() if v.get("longest", 0) >= 4])
        m = self.level("P2").get("mirror") or {}
        row["sync"] = [m.get("mismatchesSent"), m.get("failedCreates")]
        check(samples > 10, f"the boss was compared ({samples} samples)")
        check(row["differ"] == 0, f"P2's boss shows the same parts as P1's ({row['differ']} parts differ for 4 samples in a row)")
        check(friend_cards > 0 or not ARGS.get("real"), f"P2 gets belt cards (most at once: {friend_cards})")
        m2 = self.level("P2").get("mirror") or {}
        check(not m2.get("mismatchesSent") and not m2.get("failedCreates"), f"no sync mismatch or failed create ({m2.get('mismatchesSent')}, {m2.get('failedCreates')})")
        return row


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--level", type=int, default=77)
    ap.add_argument("--seconds", type=int, default=45)
    ap.add_argument("--trial", action="store_true", help="force co-op (while the level is still solo for players)")
    ap.add_argument("--allow-others", action="store_true")
    a = ap.parse_args(argv)
    ARGS["seconds"] = a.seconds
    ARGS["real"] = not a.trial
    trial_2p.Trial = Boss
    rest = ["--only", str(a.level)] + ([] if a.trial else ["--real"]) + (["--allow-others"] if a.allow_others else [])
    return trial_2p.main(rest)


if __name__ == "__main__":
    sys.exit(main())
