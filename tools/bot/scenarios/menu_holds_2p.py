"""A game menu (pause, Settings, Almanac) owns the time: the host's wait for a friend never starts time under it (co-op menus, goal 3).
  Level 2 together; P1 hosts, P2 is the friend.
  3: P2's link drops (no Bye): P1 waits (time 0). P1 opens its pause menu, "continue without" ends the wait: time must stay 0 behind the menu.
  4: P1 resumes: time returns to the pre-wait scale. 5: same with Settings and Almanac (a latecomer picking is waited for).
  6: speed 2 kept: a wait that begins before the menu opens restores 2 (the menu's 0 is never saved).
  7: the HostPaused bit follows Settings on a friend that mirrors the running level.
  Screenshots of both copies at steps 3 and 5 (visible windows); no sync mismatch.

  py -I tools/bot/scenarios/menu_holds_2p.py [--allow-others] [--min-free-gb N]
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
STEPS = {
    1: "launch P1 and P2",
    2: "P1 hosts, P2 joins; level 2 together; baseline: no menu, time 1",
    3: "P2's link drops: P1 waits; P1's pause menu, continue without: time stays 0 behind the menu",
    4: "P1 resumes: time back to the value before the wait",
    5: "a latecomer is waited for: Settings and Almanac keep time 0 after continue without; back, resume: time back",
    6: "speed 2: a wait begun before the menu, menu opened, continue without, resume: speed 2 (menu's 0 never saved)",
    7: "P2 mirrors the running level: P1 Settings sets hostPaused on P2, resume clears it",
    8: "back to the menu, isolation checks",
}
base.STEPS = STEPS
SUNFLOWER, PEASHOOTER = 1, 0


class MenuHolds(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def gp(self, c, op="state"):
        return self.call(c, "guest-pause", op=op)

    def menu(self, c="P1"):
        return self.call(c, "menu-up")

    def waiting(self):
        return self.call("P1", "waiting")

    def wait_for(self, what, timeout_s=30):
        def probe():
            w = self.waiting()
            return (None if w["for"] and w["timeScale"] == 0 else str(w)), w
        w, _ = until(what, timeout_s, probe)
        return w

    def hold_samples(self, what, status, secs=3.0):
        statuses = (status,) if isinstance(status, str) else status
        end = time.time() + secs
        n = 0
        while time.time() < end:
            m = self.menu()
            check(m["timeScale"] == 0 and m["status"] in statuses and m["menuUp"], f"{what}: time stays 0 behind the menu (sample {n}: {m})")
            n += 1
            time.sleep(0.25)

    def open_pause(self):
        s = self.gp("P1", "open")
        check(s["where"] == 2 and s["status"] == "Pause", f"P1's pause menu is open ({s})")

    def resume(self, scale):
        s = self.gp("P1", "resume")
        check(s["where"] == 0 and s["status"] == "InGame", f"P1 resumed ({s})")
        until(f"time back to {scale}", 8, lambda: (lambda m: (None if abs(m["timeScale"] - scale) < 0.001 else str(m), m))(self.menu()))

    def rejoin_waiting(self):
        """P2 leaves and joins again: it is picking cards, so P1 waits for it (as late_2p.py join_late)."""
        self.call("P2", "leave")
        self.join("P2")
        return self.wait_for("P1 waits for the latecomer", 30)

    def run(self, min_free_gb, allow_others):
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
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=SUNFLOWER, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)
        self.call("P1", "timescale", value=1.0)
        m = self.menu()
        check(not m["menuUp"] and m["timeScale"] == 1, f"baseline: no menu, time 1 ({m})")
        base_scale = m["timeScale"]

        self.step(3)
        self.call("P2", "drop-link")
        w = self.wait_for("P1 waits for the dropped friend", 40)
        say(f"      P1 waits for: {w['for']}")
        self.open_pause()
        self.call("P1", "continue-without")
        self.hold_samples("wait ended under the pause menu", "Pause")
        self.soft("shot", lambda: self.shots("wait-ended-under-menu"))

        self.step(4)
        self.resume(base_scale)

        self.step(5)
        self.rejoin_waiting()
        self.open_pause()
        self.gp("P1", "settings")
        check(self.gp("P1")["where"] == 1, "P1 is in Settings (its pause menu under it; the game keeps status Pause there)")
        self.call("P1", "continue-without")
        self.hold_samples("wait ended under Settings", ("Pause", "OpenOptions"))
        self.gp("P1", "back")
        self.gp("P1", "almanac")
        check(self.gp("P1")["where"] == 1, "P1 is in the Almanac (its pause menu under it)")
        self.hold_samples("under the Almanac", ("Pause", "Almanac"), 1.5)
        self.soft("shot", lambda: self.shots("wait-ended-under-almanac"))
        self.gp("P1", "back")
        self.resume(base_scale)

        self.step(6)
        self.call("P1", "timescale", value=2.0)
        self.rejoin_waiting()   # the wait begins with the scale at 2: that is what must come back
        self.open_pause()
        self.call("P1", "continue-without")
        self.hold_samples("slow-speed wait ended under the menu", "Pause", 1.5)
        self.resume(2.0)
        self.call("P1", "timescale", value=1.0)

        self.step(7)
        self.call("P2", "leave")
        self.join("P2")
        self.wait_for("P1 waits for the latecomer", 30)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 90)
        # A rejoining friend keeps its saved cards (its Peashooter is already in its bank), so it only presses Start.
        self.call("P2", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 40)
        until("P1 runs again", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))
        self.open_pause()
        self.gp("P1", "settings")
        check(self.gp("P1")["where"] == 1, "P1 is in Settings (its pause menu under it; the game keeps status Pause there)")
        s2 = until("P2 sees the host paused", 8, lambda: (lambda s: (None if s.get("hostPaused") else str(s), s))(self.gp("P2")))[0]
        say(f"      P2: hostPaused {s2.get('hostPaused')}")
        self.gp("P1", "back")
        # A plain pause and resume (no wait in between): the game's own resume puts its own speed back, whatever the test op set.
        s = self.gp("P1", "resume")
        check(s["where"] == 0 and s["status"] == "InGame", f"P1 resumed ({s})")
        until("P1's time runs again", 8, lambda: (lambda m: (None if m["timeScale"] > 0 else str(m), m))(self.menu()))
        until("P2 sees the host running", 8, lambda: (lambda s: (None if not s.get("hostPaused") else str(s), s))(self.gp("P2")))

        self.step(8)
        time.sleep(3.0)
        f = self.level("P2").get("mirror") or {}
        h = self.level("P1").get("mirror") or {}
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")
        self.soft("to menu", lambda: self.call("P1", "to-menu", timeout_s=40))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "menu-holds-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            MenuHolds(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("MENU HOLDS RUN PASSED" if finished and clean else "MENU HOLDS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
