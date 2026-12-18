"""Endings (2026-12-10): friends see the same lose screen, award drop and award screen as the host, and the same level intro.
P1 hosts, P2 is the friend; adventure level 2 together.
  1  launch P1 and P2, names, session
  2  level 2: P1 picks Sunflower, P2 Peashooter. Let's Rock: the intro (camera move, Ready Set Plant, in game) on both within 0.3 s
  3  P1 forces the game's own lose: both show the lose screen with the same reason, at the same moment, time stopped; the level is
     still open for P2 (it is not thrown into the lobby); P2's Retry button does nothing (the host decides); a scripted late player
     who joins during the screen is shown it too
  4  P1 presses Retry as the game does: P2 follows into the same level again; intro again within 0.3 s
  5  P1 forces the game's own win: both lawns have the trophy (the drop) at the same place; P1 picks it up: P2's trophy plays the win
     animation; both show "Level Complete" with the same numbers at the same moment; P2's Close does nothing (the host decides)
  6  P1 presses Close as the game does: the next step (next level or menu) happens on both
  7  back to the menu, isolation checks
Screenshots of both copies at each stage (grid files). Nothing is launched by this file's tests; the run needs the two test copies.

  py -I tools/bot/scenarios/endings_2p.py [--allow-others] [--min-free-gb N]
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
import fakepeer  # noqa: E402
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
SIMULTANEOUS_S = 0.3   # the two copies' same moment, wall clock (both copies run on this machine)
SUNFLOWER, PEASHOOTER, WALLNUT = 1, 0, 3
STEPS = {
    1: "launch P1 and P2, names, session",
    2: "level 2 together: Let's Rock; camera move, Ready Set Plant and in-game on both within 0.3 s",
    3: "P1 forces the lose: both show the lose screen (same reason, same moment); P2's Retry does nothing; a late player is shown it",
    4: "P1 presses Retry: P2 follows into the level again; the intro again within 0.3 s",
    5: "P1 forces the win: the trophy on both; P1 picks it up; both show Level Complete (same numbers, same moment); P2's Close does nothing",
    6: "P1 presses Close: the next step on both",
    7: "back to the menu, isolation checks",
}
base.STEPS = STEPS


def apart_s(a, b):
    return abs(a - b) / 1000.0


class Endings(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def ending(self, c, op="state", **kw):
        return self.call(c, "ending", op=op, **kw)

    def wait_ending(self, what, c, ok, timeout_s=20):
        def probe():
            s = self.ending(c)
            return (None if ok(s) else f"{c}: menus {s.get('menus')} board {s.get('board')} status {s.get('status')}"), s
        s, _ = until(what, timeout_s, probe)
        return s

    def marks(self, c):
        return self.ending(c, "marks")

    def same_moment(self, what, key, wait_s=0):
        """Both copies stamped the same event (a key of the probe's marks) within 0.3 s; P2 not before P1."""
        m1, m2 = self.marks("P1"), self.marks("P2")
        check(key in m1 and key in m2, f"{what}: both copies stamped {key} (P1 {m1.get(key)}, P2 {m2.get(key)})")
        d = (m2[key] - m1[key]) / 1000.0
        say(f"      {what}: P2 is {d:+.3f} s from P1")
        check(abs(d) <= SIMULTANEOUS_S, f"{what}: the two copies are within {SIMULTANEOUS_S} s ({d:+.3f} s)")
        return d

    def start_level(self):
        """Card screen to Let's Rock, with the probes cleared first; returns once both lawns run."""
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=SUNFLOWER, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        for c in COPIES:
            self.ending(c, "clear-marks")
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 40)

        def both_in_game():
            m = [self.marks(c) for c in COPIES]
            return (None if all("in_game" in x for x in m) else f"marks {[sorted(k for k in x if k != 'now') for x in m]}"), m
        until("both copies finished their intro", 40, both_in_game)
        self.call("P1", "timescale", value=1.0)

    def check_intro(self):
        for key, what in (("lets_rock", "Let's Rock"), ("cam_move", "the camera moves"), ("rsp", "Ready Set Plant"), ("in_game", "the level runs")):
            d = self.same_moment("intro: " + what, key)
            if key == "lets_rock":
                check(d >= -0.05, f"the friend starts after the host's own Let's Rock, not before ({d:+.3f} s)")

    def run(self, min_free_gb, allow_others=False):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.build_hash = self.bots["P1"].status().get("buildHash")
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")

        self.step(2)
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.start_level()
        self.check_intro()
        self.soft("shot", lambda: self.shots("running"))

        self.step(3)
        s2 = self.ending("P2")
        check(s2["hooksOk"], f"P2's end screen hooks are in ({s2.get('hooksOk')})")
        check(not s2["loseScreen"] and not s2["awardScreen"], "no end screen before the loss")
        reason = "A zombie entered your house!"
        self.call("P1", "force-lose", reason=reason)
        s1 = self.wait_ending("P1 shows its lose screen", "P1", lambda s: s["loseScreen"], 10)
        s2 = self.wait_ending("P2 shows the lose screen too", "P2", lambda s: s["loseScreen"], 10)
        self.same_moment("lose screen", "lose_screen")
        check(s1["timeScale"] == 0 and s2["timeScale"] == 0, f"time is stopped on both (P1 {s1['timeScale']}, P2 {s2['timeScale']})")
        check(s2["onScreen"] == "Lose", f"P2 knows it is on the host's lose screen ({s2['onScreen']})")
        t1, t2 = s1.get("loseText") or [], s2.get("loseText") or []
        say(f"      lose text P1 {t1}, P2 {t2}")
        check(t1 and sorted(t1) == sorted(t2), "the lose screen says the same on both")
        check(any(reason in t for t in t2), f"P2's screen has the host's reason \"{reason}\"")
        lv2 = self.level("P2")
        check(lv2.get("board") and lv2.get("phase") == "Started", f"P2 is still in the level, not thrown into the lobby ({lv2.get('phase')})")
        self.soft("shot", lambda: self.shots("lose"))
        r = self.ending("P2", "press", what="retry")
        time.sleep(1.0)
        s2 = self.ending("P2")
        lv2 = self.level("P2")
        check(s2["loseScreen"] and s2["board"] and lv2.get("phase") == "Started", f"P2's Retry did nothing: still on the lose screen in the level ({lv2.get('phase')})")
        # a late player joins during the screen: the host sends it the lawn and the screen
        late = fakepeer.LevelBot("127.0.0.1", lvl.PORT, self.build_hash, "Late", lvl.PASSWORD, unlocked=list(range(50)), picks=[(WALLNUT, False)])
        late.start()
        try:
            until("the late player is shown the host's lose screen", 30, lambda: (None if any(c["kind"] == 1 for c in late.end_cues) else f"cues {late.end_cues}", None))
            check(late.end_cues[0]["text"] == reason, f"the late player's cue has the reason ({late.end_cues[0]['text']})")
        finally:
            late.stop()
        time.sleep(1.5)
        check(self.ending("P2")["loseScreen"], "P2 stays on the lose screen when the late player comes and goes")

        self.step(4)
        old_seq = self.level("P2").get("seq")
        self.ending("P1", "press", what="retry")
        self.wait_level("P2 follows into the level again", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking" and v.get("seq") != old_seq, 60)
        check(not self.ending("P2")["loseScreen"], "P2's lose screen is gone")
        self.start_level()
        self.check_intro()
        self.soft("shot", lambda: self.shots("after-retry"))

        self.step(5)
        self.call("P1", "force-win")
        s1 = self.wait_ending("P1 has the trophy", "P1", lambda s: s["prizes"], 10)
        s2 = self.wait_ending("P2 has the trophy", "P2", lambda s: s["prizes"], 10)
        self.soft("shot", lambda: self.shots("trophy-dropping"))
        time.sleep(4.0)
        p1 = self.ending("P1")["prizes"][0]
        p2 = self.ending("P2")["prizes"][0]
        say(f"      trophy P1 ({p1['x']}, {p1['y']}) P2 ({p2['x']}, {p2['y']})")
        check(abs(p1["x"] - p2["x"]) < 0.5 and abs(p1["y"] - p2["y"]) < 0.5, "the trophy is in the same place on both")
        self.soft("shot", lambda: self.shots("trophy-landed"))
        self.call("P1", "fake-click", x=p1["x"], y=p1["y"])
        self.soft("shot", lambda: self.shots("trophy-picked-up"))
        s1 = self.wait_ending("P1 shows Level Complete", "P1", lambda s: s["awardScreen"], 30)
        s2 = self.wait_ending("P2 shows Level Complete too", "P2", lambda s: s["awardScreen"], 30)
        self.same_moment("award screen", "award_screen")
        check(s2["onScreen"] == "Result", f"P2 knows it is on the host's award screen ({s2['onScreen']})")
        r1, r2 = s1.get("resultText") or [], s2.get("resultText") or []
        say(f"      result text P1 {r1}")
        say(f"      result text P2 {r2}")
        check(r1 and sorted(r1) == sorted(r2), "the Level Complete screen says the same on both (the host's numbers)")
        self.soft("shot", lambda: self.shots("award"))
        time.sleep(2.0)   # the white fade is over: the screen itself on both
        self.soft("shot", lambda: self.shots("award-later"))
        for c in COPIES:
            self.soft("dump", lambda c=c: self.call(c, "dump-ui", path=os.path.abspath(os.path.join(self.out, f"ui-award-{c}.json"))))
        self.ending("P2", "press", what="close")
        time.sleep(1.0)
        s2 = self.ending("P2")
        lv2 = self.level("P2")
        check(s2["awardScreen"] and s2["board"] and lv2.get("phase") == "Started", f"P2's Close did nothing: still on the award screen in the level ({lv2.get('phase')})")

        self.step(6)
        old_seq = self.level("P2").get("seq")
        self.ending("P1", "press", what="close")

        def next_step():
            v1, v2 = self.level("P1"), self.level("P2")
            s2n = self.ending("P2")
            moved = (not s2n["awardScreen"]) and (v2.get("seq") != old_seq or not v2.get("board"))
            return (None if moved else f"P1 {short(v1)} / P2 {short(v2)}"), (v1, v2)
        (v1, v2), _ = until("the game's next step reaches both copies", 60, next_step)
        say(f"      next: P1 on board {v1.get('board')} level {v1.get('seq')}; P2 on board {v2.get('board')} level {v2.get('seq')} phase {v2.get('phase')}")
        self.soft("shot", lambda: self.shots("next-step"))

        self.step(7)
        self.soft("to menu", lambda: self.call("P1", "to-menu", timeout_s=40))
        self.wait_level("P2 left the level", "P2", lambda v: not v.get("board"), 40)
        self.assert_isolated(COPIES)


def short(v):
    return {k: v.get(k) for k in ("seq", "phase", "board", "gameStatus")}


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "endings-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Endings(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("ENDINGS RUN PASSED" if finished and clean else "ENDINGS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
