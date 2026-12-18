"""A friend's pause menu follows the host's (owner 2026-12-09). Level 2 together; P1 hosts, P2 is the friend.
  P1 opens its pause menu: P2 gets the game's own menu (not only the strip), Restart hidden and blocked. P2 moves a volume
  slider: only P2's setting changes. P1 resumes: P2's menu closes by itself and the lawns run on together. P1 pauses
  again while P2 is in Settings: P1 resumes, P2 stays in Settings; back at the top menu it closes. P2 closes its own menu
  while P1 is paused: the strip shows, MENU opens it again. Main Menu on P2 asks "Leave the session?" and leaves as the
  Leave button does; P1 plays on. Screenshots of both copies at each step; no sync mismatch.

  py -I tools/bot/scenarios/guest_pause_2p.py [--allow-others] [--min-free-gb N]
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
    2: "P1 hosts, P2 joins; level 2 together",
    3: "P1 opens its pause menu: P2's own pause menu opens, Restart hidden; Restart called on P2 is blocked",
    4: "P2 moves its music slider: P2's setting only, P1's unchanged",
    5: "P1 resumes: P2's menu closes by itself, both lawns run at P1's speed",
    6: "P1 pauses, P2 opens Settings, P1 resumes: P2 stays in Settings; back: the menu closes",
    7: "P1 pauses, P2 presses Resume: it arms (a friend cannot dismiss the menu alone); P2's MENU opens no second menu; P1 resumes: closed",
    8: "no sync mismatch; P1 pauses, P2 presses Main Menu: \"Leave the session?\", Yes leaves; P1 plays on",
    9: "back to the menu, isolation checks",
}
base.STEPS = STEPS
SUNFLOWER, PEASHOOTER = 1, 0


class GuestPause(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def gp(self, c, op="state"):
        return self.call(c, "guest-pause", op=op)

    def wait_gp(self, what, c, ok, timeout_s=8):
        def probe():
            s = self.gp(c)
            return (None if ok(s) else str(s)), s
        s, _ = until(what, timeout_s, probe)
        return s

    def host_pause(self):
        s = self.gp("P1", "open")
        check(s["where"] == 2 and s["status"] == "Pause", f"P1's pause menu is open ({s})")
        return self.wait_gp("P2's pause menu opens for P1's", "P2", lambda s: s["where"] == 2 and s["ours"] and s["hostMenu"])

    def host_resume(self):
        s = self.gp("P1", "resume")
        check(s["where"] == 0 and s["status"] == "InGame", f"P1 resumed ({s})")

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
        s2 = self.gp("P2")
        check(s2["hooksOk"], f"P2's guest pause hooks are in ({s2})")
        check(s2["where"] == 0 and not s2["strip"], f"P2 has no menu and no strip before the pause ({s2})")
        self.soft("shot", lambda: self.shots("running"))

        self.step(3)
        s2 = self.host_pause()
        say(f"      P2: {s2}")
        b = s2["buttons"] or {}
        check(not b.get("restart") and not b.get("checkRestart") and not b.get("save"), f"P2's Restart, restart check and save are hidden ({b}, hidden {s2['hidden']})")
        check(b.get("quit") and b.get("resume"), f"P2 keeps Main Menu and Resume ({b})")
        check(not s2["strip"], "no strip over P2's menu")
        check(s2["timeScale"] == 0, f"P2's lawn is paused ({s2['timeScale']})")
        self.soft("shot", lambda: self.shots("host-paused-guest-menu"))
        r = self.gp("P2", "restart")
        check(r["joined"] and r["board"] and r["where"] == 2, f"Restart on P2 is blocked: still in the session and the level ({r})")

        self.step(4)
        m1 = self.gp("P1")["music"]
        m2 = self.gp("P2")["music"]
        target = 0.25 if abs(m2 - 0.25) > 0.05 else 0.6
        ms = self.call("P2", "menu-stack", set=f"MusicValue={target}")
        say(f"      P2 sliders: {ms.get('sliders')}")
        time.sleep(0.5)
        a2, a1 = self.gp("P2")["music"], self.gp("P1")["music"]
        check(abs(a2 - target) < 0.02, f"P2's music volume is now {target} (was {m2}, is {a2})")
        check(abs(a1 - m1) < 0.001, f"P1's music volume is unchanged ({m1} -> {a1})")
        self.soft("shot", lambda: self.shots("guest-volume"))

        self.step(5)
        self.host_resume()
        s2 = self.wait_gp("P2's menu closes by itself", "P2", lambda s: s["where"] == 0 and s["status"] == "InGame" and not s["strip"])
        time.sleep(1.0)
        t1, t2 = self.gp("P1")["timeScale"], self.gp("P2")["timeScale"]
        check(abs(t1 - t2) < 0.01 and t1 > 0, f"both lawns run at P1's speed (P1 {t1}, P2 {t2})")
        self.soft("shot", lambda: self.shots("host-resumed-guest-closed"))

        self.step(6)
        self.host_pause()
        s2 = self.gp("P2", "settings")
        check(s2["where"] == 1, f"P2 is in Settings, its menu under it ({s2})")
        self.host_resume()
        time.sleep(2.0)
        s2 = self.gp("P2")
        check(s2["where"] == 1 and not s2["hostMenu"], f"P1 resumed; P2 still in Settings ({s2})")
        self.soft("shot", lambda: self.shots("guest-in-settings-after-resume"))
        s2 = self.gp("P2", "back")
        say(f"      P2 back from {s2.get('popped')}")
        s2 = self.wait_gp("back at the top menu: it closes", "P2", lambda s: s["where"] == 0 and s["status"] == "InGame")
        time.sleep(0.5)
        t1, t2 = self.gp("P1")["timeScale"], self.gp("P2")["timeScale"]
        check(abs(t1 - t2) < 0.01, f"P2 runs at P1's speed again (P1 {t1}, P2 {t2})")
        self.soft("shot", lambda: self.shots("guest-back-closed"))

        self.step(7)
        self.host_pause()
        s2 = self.gp("P2", "resume")
        check(s2["where"] == 2 and s2["timeScale"] == 0, f"P2's Resume does not close the menu alone: the host's pause stands ({s2})")
        def armed():   # the button text is set on the next frame
            st = self.gp("P2")
            return (None if st["armed"] and st["resumeText"] == "Click Again" else f"armed {st['armed']}, text {st['resumeText']!r}", st)
        until("P2's Resume is armed and says so", 1.5, armed)
        top = s2["top"]
        s2 = self.gp("P2", "press-menu")
        check(s2["where"] == 2 and s2["top"] == top, f"MENU while the menu is open does not stack a second one ({s2['top']})")
        self.soft("shot", lambda: self.shots("guest-resume-armed"))
        self.host_resume()
        self.wait_gp("P2's menu closes with P1's", "P2", lambda s: s["where"] == 0 and not s["strip"] and s["status"] == "InGame")

        self.step(8)
        time.sleep(3.0)   # a sync check or two after all the pausing
        f = self.level("P2").get("mirror") or {}
        h = self.level("P1").get("mirror") or {}
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")
        self.host_pause()
        q = self.gp("P2", "quit")
        say(f"      P2 Main Menu: {q}")
        check(q["joined"] and q["board"], f"Main Menu alone does not leave: it asks first ({q})")
        # The question is rewritten by the next frames (GuestPauseMenu.Frame), not inside the press itself.
        q = self.wait_gp("P2's quit question asks to leave", "P2", lambda s: bool(s.get("askedWith")) and not s["askedWith"].startswith("none"))
        check(q["joined"] and q["board"], f"still in the session while the question is up ({q})")
        say(f"      P2 quit question: {q['askedWith']}")
        self.soft("shot", lambda: self.shots("guest-main-menu-question"))
        y = self.gp("P2", "confirm-quit")
        check(not y["joined"], f"Yes leaves the session as the Leave button does ({y})")
        self.wait_level("P2 back at the menu", "P2", lambda lv: not lv.get("board"), 30)
        s1 = self.gp("P1")
        check(s1["board"] and s1["where"] == 2, f"P1 is still in its level with its menu ({s1})")
        self.host_resume()
        time.sleep(2.0)
        self.soft("shot", lambda: self.shots("guest-left-host-plays"))

        self.step(9)
        self.soft("to menu", lambda: self.call("P1", "to-menu", timeout_s=40))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "guest-pause-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            GuestPause(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("GUEST PAUSE RUN PASSED" if finished and clean else "GUEST PAUSE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
