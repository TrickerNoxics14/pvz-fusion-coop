"""Roof level together (41). The level places flower pots itself; both players plant on them. P2 plants by its own
clicks at the pots' real positions (roof rows slope), shovels one, and the level is played until it ends.

  py -I tools/bot/scenarios/roof_2p.py [--allow-others] [--min-free-gb N]
"""
import argparse
import datetime
import os
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
base.STEPS = {1: "launch", 2: "roof level together", 3: "friend plants on pots and shovels", 4: "play it out", 5: "leave"}
POT, PEASHOOTER, SUNFLOWER, WALLNUT = 27, 0, 1, 3
LEVEL = 41


class Roof(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def lawn_plants(self, c="P1"):
        return self.call(c, "lawn").get("plants") or []

    def cell_plants(self, row, col, c="P1"):
        return sorted(p["type"] for p in self.play(c).get("plants") or [] if p["row"] == row and p["col"] == col)

    def pot_positions(self):
        """(row, col) -> a pot's world position on P2, rows and columns from geometry (the listing's row labels do not
        follow the sloped roof): columns by x, and within a column top (highest y) first."""
        pots = [(round(p["x"], 1), p["y"], p["x"]) for p in self.lawn_plants("P2") if p.get("type") == POT]
        cols = sorted({x for x, _, _ in pots})
        pos = {}
        for ci, cx in enumerate(cols):
            col = sorted([q for q in pots if q[0] == cx], key=lambda q: -q[1])
            for ri, (_, y, x) in enumerate(col):
                pos[(ri, ci)] = (x, y)
        return pos

    def friend_plant(self, t, pos, row, col, expect="Ok"):
        until("P2 card ready", 40, lambda: (None if (lambda k: k["cd"] >= k["fullCd"])(self.card("P2", t)) else "cooling", None))
        n0 = self.reply_count()
        r0 = (self.play("P2").get("replies") or {}).get(expect, 0)
        k = self.card("P2", t)
        self.click("P2", k["x"], k["y"], wait=0.6)
        x, y = pos[(row, col)]
        self.click("P2", x, y + 0.35, wait=0.4)
        until("P2's reply", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        p = self.play("P2")
        check((p.get("replies") or {}).get(expect, 0) == r0 + 1, f"P2 planting {t} by clicking a pot: {expect} ({p.get('replies')}, \"{p.get('lastText')}\")")
        time.sleep(0.4)
        mine = [q for q in self.play("P1").get("plants") or [] if q["type"] == t and q.get("owner") == 1]
        check(bool(mine), f"P1 has P2's plant ({mine})")
        # The plant must stand on the pot that was clicked, judged by position (not by any row numbering).
        for c in COPIES:
            def landed(c=c):
                new = [q for q in self.lawn_plants(c) if q.get("type") == t]
                near = [min(pos, key=lambda k: (pos[k][0] - q["x"]) ** 2 + (pos[k][1] - q["y"]) ** 2) for q in new]
                return (None if (row, col) in near else f"clicked pot {(row, col)}, plants of type {t} stand on {near}", None)
            until(f"{c}: type {t} stands on the clicked pot", 6, landed)
            say(f"      {c}: pot {pos[(row, col)]}, plants {[(q['x'], q['y']) for q in self.lawn_plants(c) if q.get('type') == t]}")
        return (mine[-1]["row"], mine[-1]["col"])

    def roof(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=LEVEL, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=SUNFLOWER, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "pick", plant=WALLNUT, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)
        self.call("P1", "timescale", value=1.0)
        until("the pots on both", 10, lambda: (None if self.pot_positions() and len([p for p in self.play("P1")["plants"] if p["type"] == POT]) == len([p for p in self.play("P2")["plants"] if p["type"] == POT]) else "not yet", None))
        pos = self.pot_positions()
        say(f"      pots at {sorted(pos)[:20]} ... ({len(pos)})")
        sample = {k: pos[k] for k in sorted(pos)[:6]}
        say(f"      sample positions {sample}")
        self.soft("shot", lambda: self.shots("start"))

        self.step(3)
        self.call("P1", "set-sun", sun=3000)
        cols = sorted({c for _, c in pos})
        far = cols[-1]
        a = self.friend_plant(PEASHOOTER, pos, 1, far)
        check(self.cell_plants(*a) == sorted([POT, PEASHOOTER]), f"P1: the Peashooter sits on a pot at {a} ({self.cell_plants(*a)})")
        until("on P2 too", 5, lambda: (None if self.cell_plants(a[0], a[1], "P2") == sorted([POT, PEASHOOTER]) else str(self.cell_plants(a[0], a[1], "P2")), None))
        w = self.friend_plant(WALLNUT, pos, 3, far)
        check(w != a and self.cell_plants(*w) == sorted([POT, WALLNUT]), f"P1: the Wall-nut sits on another pot at {w} ({self.cell_plants(*w)})")
        self.soft("shot", lambda: self.shots("planted"))
        # Shovel: the top plant goes, the pot stays (as the game's shovel does on a stack).
        n0 = self.reply_count()
        b = self.call("P2", "bank")
        self.click("P2", b["shovelX"], b["shovelY"], wait=0.6)
        x, y = pos[(3, far)]
        self.click("P2", x, y + 0.35, wait=0.4)   # the same spot the Wall-nut was planted from
        until("P2's shovel reply", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        time.sleep(0.5)
        check(self.cell_plants(*w) == [POT], f"the Wall-nut went, the pot stayed ({self.cell_plants(*w)})")
        until("same on P2", 5, lambda: (None if self.cell_plants(w[0], w[1], "P2") == [POT] else str(self.cell_plants(w[0], w[1], "P2")), None))
        self.soft("shot", lambda: self.shots("shovelled"))

        self.step(4)
        end = time.monotonic() + 150
        result = "time up"
        diff = None
        while time.monotonic() < end:
            for (r, c) in sorted(pos):
                if c <= 1:
                    try:
                        self.call("P1", "plant", type=PEASHOOTER, row=r, col=c)
                    except Exception:  # noqa: BLE001
                        pass
            self.call("P1", "set-sun", sun=3000)
            time.sleep(6)
            a = sorted((p["type"], p["row"], p["col"]) for p in self.play("P1").get("plants") or [])
            bb = sorted((p["type"], p["row"], p["col"]) for p in self.play("P2").get("plants") or [])
            if a != bb:
                time.sleep(1.0)
                a = sorted((p["type"], p["row"], p["col"]) for p in self.play("P1").get("plants") or [])
                bb = sorted((p["type"], p["row"], p["col"]) for p in self.play("P2").get("plants") or [])
                if a != bb:
                    diff = (sorted(set(a) - set(bb)), sorted(set(bb) - set(a)))
            self.soft("shot", lambda: self.shots("playing"))
            if self.call("P1", "lawn").get("prizes"):
                result = "won"
                break
            if self.level("P1").get("gameStatus") != "InGame":
                result = "ended: " + str(self.level("P1").get("gameStatus"))
                break
        m1, m2 = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        say(f"RESULT roof {LEVEL}: {result}; mismatches {m2.get('mismatchesSent')}/{m1.get('hostMismatches')}; failed creates {m2.get('failedCreates')}; plant difference {diff}")
        check(diff is None, "both lawns kept the same plants")
        check(not m2.get("mismatchesSent") and not m1.get("hostMismatches") and not m2.get("failedCreates"), "no sync mismatch and nothing failed to build")
        self.soft("shot", lambda: self.shots("end"))
        self.step(5)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "roof-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Roof(out_dir).roof(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("ROOF RUN PASSED" if finished and clean else "ROOF RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
