"""Six players and the effect-heavy plants (owner 2026-12-10, after the missing-effects rounds): P1 (host) and P2 are real
copies, Carol, Dave, Erin and Finn scripted. After everyone has planted, the host plants the plants whose effects were
added for friends (lasers, beams, flies, squashes, fire rows, ice, the furnace, the magnet nut, the sun cannon...),
zombies walk in on every row, and for 30 s the run watches:
  - the host's frame times and how much it sends (five friends get every effect),
  - that P2 draws what P1 draws (census of visible renderers by name, as census_2p),
  - that every scripted player stays in and no sync mismatch or failed create shows.

  py -I tools/bot/scenarios/six_effects.py [--allow-others] [--min-free-gb N]
"""
import json
import os
import re
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)

import six_players  # noqa: E402

mir, base = six_players.mir, six_players.base
say, check, until = base.say, base.check, base.until
# Day level 2: the night-only plants (lanterns, sleeping mushrooms) still make their effects when awake ones fire.
EFFECT_PLANTS = [937, 975, 1079, 1358, 5004, 5008, 304, 926, 1277, 961, 911, 1110, 1109, 357, 16, 10]
FREE_CELLS = [(r, c) for c in (5, 6, 7, 8, 1, 0) for r in range(5)]
SECONDS = 30
# Renderer names that differ by design or by the moment (cursors, the planting preview, blinks) - see census_2p.
NOISE = re.compile(r"Cursor|S:shadow|S:box|arrow|blink|Blink", re.I)


class SixEffects(six_players.Six):
    def extra(self, friends):
        say(); say(f"--- step 3b: effect plants and zombies, {SECONDS} s"); self.mark("step 3b")
        self.call("P1", "set-sun", sun=9999)
        cells = [c for c in FREE_CELLS if c not in {(p[1], p[2]) for p in self.plants("P1")}]
        planted = []
        for t, (r, c) in zip(EFFECT_PLANTS, cells):
            try:
                if self.call("P1", "plant", type=t, row=r, col=c):
                    planted.append(t)
            except Exception as ex:  # noqa: BLE001
                say(f"      type {t}: not planted ({str(ex)[:80]})")
        say(f"      effect plants: {planted}")
        self.mark(f"effect plants {planted}")
        host_seen, friend_seen, samples, timeline = {}, {}, 0, []
        t0 = time.time()
        next_wave, shot = 0.0, 0
        while time.time() - t0 < SECONDS:
            now = time.time() - t0
            if now >= next_wave:
                next_wave = now + 2.0
                for r in range(5):
                    self.soft("zombie", lambda r=r: self.call("P1", "mirror-test-spawn", kind="zombie", type=(2 if r % 2 else 0), row=r))
            a, b = self.call("P1", "census"), self.call("P2", "census")
            samples += 1
            timeline.append({"t": round(now, 2), "host": a.get("counts") or {}, "friend": b.get("counts") or {},
                             "hostPm": [a.get("pm"), a.get("status"), a.get("timeScale")], "friendPm": [b.get("pm"), b.get("status"), b.get("timeScale")]})
            for k in (a.get("counts") or {}):
                host_seen[k] = host_seen.get(k, 0) + 1
            for k in (b.get("counts") or {}):
                friend_seen[k] = friend_seen.get(k, 0) + 1
            if shot < 3 and now > 8 + shot * 8:
                shot += 1
                self.soft("shot", lambda n=shot: self.shots(f"effects-{n}"))
            time.sleep(0.4)
        with open(os.path.join(self.out, "census-timeline.json"), "w", encoding="utf-8") as f:   # every sample, both copies
            json.dump(timeline, f)
        # Objects the friend still shows at the end and the host does not: what they are made of (leftover hunt).
        # Stuck: more on P2 than on P1 in each of the last 5 samples (~2 s; a friend shows things ~0.1-0.4 s after the host).
        tail = timeline[-5:]
        keys = set(tail[-1]["friend"]) if tail else set()
        stuck = sorted({k.split(":", 1)[1].split("/")[0] for k in keys
                        if k.startswith("R:") and all(s["friend"].get(k, 0) > s["host"].get(k, 0) for s in tail)})
        detail = {}
        for name in stuck[:30]:
            try:
                detail[name] = {"P2": self.call("P2", "census", detail=name), "P1": self.call("P1", "census", detail=name)}
            except Exception as ex:  # noqa: BLE001
                detail[name] = {"error": str(ex)[:200]}
        with open(os.path.join(self.out, "leftovers.json"), "w", encoding="utf-8") as f:
            json.dump({"stuck": stuck, "detail": detail}, f, indent=1)
        say(f"      friend-only at the end: {stuck}")
        # Items a friend must never have alone: a friend's own game made one (an animation event on a mirrored plant), or
        # the host's went and the friend's stayed.
        lone = [n for n in stuck if n in ("Ferilize", "SproutPotPrize", "Bucket", "PortalHeart", "Pickaxe", "PrismLine")]
        check(not lone, f"no item only on P2 at the end ({lone})")
        missing = {k: v for k, v in host_seen.items() if v >= 4 and k not in friend_seen and not NOISE.search(k)}
        say(f"      census: {samples} samples, {len(host_seen)} names on P1, {len(friend_seen)} on P2")
        for k, v in sorted(missing.items(), key=lambda kv: -kv[1])[:20]:
            say(f"        MISSING on P2: {k}  (P1 in {v} of {samples})")
        players = mir.util.players_of(self.bots["P1"].status()) or []
        check(len(players) == 6, f"all six still in under the effects ({players})")
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), f"no sync mismatch or failed create on P2 ({m.get('mismatchesSent')}, {m.get('failedCreates')})")
        check(not missing, f"P2 draws what P1 draws ({len(missing)} names missing)")
        # Finished effects go back to the game's pool on the friend as on the host (4.2's lawn tick drives them; a friend's
        # lawn tick is off while it mirrors): the friend's live particles stay near the host's, they do not pile up.
        hp, fp = (timeline[-1]["hostPm"][0] or {}).get("active"), (timeline[-1]["friendPm"][0] or {}).get("active")
        check(hp is not None and fp is not None and fp <= hp + 40, f"P2's live effects do not pile up (P1 {hp}, P2 {fp})")
        self.effect_marks = (t0, time.time())


def main(argv=None):
    return six_players.main(argv, cls=SixEffects, prefix="six-effects-", label="SIX EFFECTS")


if __name__ == "__main__":
    sys.exit(main())
