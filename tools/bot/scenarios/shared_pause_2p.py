"""Anyone can pause everyone (owner 2026-12-10). Level 2 together; P1 hosts, P2 is the friend.
  A friend's MENU or Esc is a request: the host's own pause menu opens and both copies show the game's pause menu with
  "<name> paused the game.". The one who paused resumes with one click; anyone else needs two (the first arms: "Click again to
  resume"). One Esc press never counts as two clicks; anyone but the pauser needs three. Settings on the top page delay a resume. Direct EnterPauseMenu calls
  become requests. Requests are ignored while a menu is up or an end screen is showing. The friend's Game Speed slider is
  hidden and its saved speed never changes. A friend who leaves while paused leaves the host with its menu.

  py -I tools/bot/scenarios/shared_pause_2p.py [--allow-others] [--min-free-gb N]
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
    3: "P2 presses MENU: the host's menu opens for both, \"<P2> paused the game.\", Game Speed hidden on P2 only; Restart on P2 blocked",
    4: "P1 resumes: the first click arms (\"Click Again\"), the arming ends after 3 s, three clicks resume both",
    5: "P2 (the pauser) resumes with one click, by button and by Esc",
    6: "one Esc press is one click, not two",
    7: "P1 pauses: P2 needs three clicks; P1 resumes its own pause with one",
    8: "settings: a resume waits for the host's top page",
    9: "direct EnterPauseMenu on P2 is a request; no second menu is stacked",
    10: "a press while a menu is up never steals the owner; P1 untouched",
    11: "P2 pauses and leaves: P1 keeps its menu and resumes; P2's saved game speed is unchanged; no mismatch; isolation checks",
}
base.STEPS = STEPS
SUNFLOWER, PEASHOOTER = 1, 0
ARM = "Click Again"


class SharedPause(play.Play):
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

    def both_menus(self, owner, who_name=None):
        s1 = self.wait_gp("P1's pause menu is open", "P1", lambda s: s["where"] == 2 and s["status"] == "Pause" and s["owner"] == owner)
        s2 = self.wait_gp("P2's pause menu opens", "P2", lambda s: s["where"] == 2 and s["hostMenu"] and s["hostPausedBy"] == owner)
        check(s1["timeScale"] == 0 and s2["timeScale"] == 0, f"both lawns are paused ({s1['timeScale']}, {s2['timeScale']})")
        return s1, s2

    def both_closed(self, what="both menus close"):
        self.wait_gp("P1 resumed", "P1", lambda s: s["where"] == 0 and s["status"] == "InGame" and s["owner"] == 255, 6)
        s2 = self.wait_gp("P2 resumed", "P2", lambda s: s["where"] == 0 and s["status"] == "InGame" and not s["strip"], 6)
        time.sleep(0.5)
        t1, t2 = self.gp("P1")["timeScale"], self.gp("P2")["timeScale"]
        check(t1 > 0 and abs(t1 - t2) < 0.01, f"{what}: both lawns run at the same speed (P1 {t1}, P2 {t2})")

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
        speed_before = self.gp("P2")["gameSpeed"]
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
        check(s2["hooksOk"] and s2["where"] == 0 and not s2["strip"], f"P2 has its hooks and no menu before the pause ({s2})")
        p2name = next((p["name"] for p in (self.bots["P1"].status().get("players") or []) if p.get("id") == 1), None)
        check(bool(p2name), "P2's name is on P1's roster")
        want = f"{p2name} paused the game."

        self.step(3)
        s2 = self.gp("P2", "press-menu")
        check(s2["where"] == 0 and s2["reqSent"] == 1, f"P2's MENU opens nothing by itself; it sent one request ({s2['where']}, {s2['reqSent']})")
        s1, s2 = self.both_menus(1)
        for c in ("P1", "P2"):
            self.bots[c].call("dump-ui", path=os.path.abspath(os.path.join(self.out, f"ui-paused-{c}.json")))
        self.soft("shot", lambda: self.shots("paused-by-friend"))
        check(s1["pausedBy"] == want and s2["pausedBy"] == want, f"both menus say \"{want}\" ({s1['pausedBy']!r}, {s2['pausedBy']!r})")
        b = s2["buttons"] or {}
        check(not b.get("restart") and not b.get("checkRestart") and not b.get("save"), f"P2's Restart, restart check and save are hidden ({b})")
        check(b.get("quit") and b.get("resume"), f"P2 keeps Main Menu and Resume ({b})")
        check(s2["speedSlider"] is False and s1["speedSlider"] is True, f"Game Speed is hidden on P2 only ({s2['speedSlider']}, {s1['speedSlider']})")
        check(not s1["strip"] and not s2["strip"], "no strip over either menu")
        self.soft("shot", lambda: self.shots("friend-paused-both-menus"))
        r = self.gp("P2", "restart")
        check(r["joined"] and r["board"] and r["where"] == 2, f"Restart on P2 stays blocked ({r})")

        self.step(4)
        s1 = self.gp("P1", "resume-click")
        check(s1["where"] == 2 and s1["status"] == "Pause", f"P1's first click does not resume ({s1['where']}, {s1['status']})")
        def armed_text(c):
            def probe():
                st = self.gp(c)
                return (None if st["armed"] and st["resumeText"] == ARM else f"armed {st['armed']}, text {st['resumeText']!r}", st)
            return probe
        s1, _ = until(f"P1's Resume says \"{ARM}\" (the text is set on the next frame)", 1.5, armed_text("P1"))
        self.soft("shot", lambda: self.shots("host-armed"))
        time.sleep(3.5)
        s1 = self.gp("P1")
        check(not s1["armed"] and s1["resumeText"] != ARM and s1["where"] == 2, f"after 3.5 s it is un-armed and its own text is back ({s1['resumeText']!r})")
        self.gp("P1", "resume-click")
        time.sleep(0.4)
        s1 = self.gp("P1", "resume-click")
        check(s1["where"] == 2 and s1["status"] == "Pause", f"two clicks do not resume: three are needed ({s1['where']}, {s1['status']})")
        time.sleep(0.4)
        self.gp("P1", "resume-click")
        self.both_closed("three clicks")

        self.step(5)
        self.gp("P2", "press-menu")
        self.both_menus(1)
        self.gp("P2", "resume-click")
        self.both_closed("the pauser's one click")
        time.sleep(1.2)
        self.gp("P2", "press-menu")
        self.both_menus(1)
        time.sleep(0.6)
        self.gp("P2", "press-esc")
        self.both_closed("the pauser's Esc")

        self.step(6)
        time.sleep(1.2)
        self.gp("P1", "press-menu")
        self.both_menus(0)
        s2 = self.gp("P2", "press-esc")
        check(s2["where"] == 2 and s2["armed"], f"one Esc on P2 only arms: the menu stays ({s2['where']}, {s2['armed']})")
        time.sleep(0.5)
        s2 = self.gp("P2", "press-esc")
        check(s2["where"] == 2, f"a second Esc 0.5 s later still only arms ({s2['where']})")
        time.sleep(0.5)
        self.gp("P2", "press-esc")
        self.both_closed("a third Esc, 0.5 s later")

        self.step(7)
        time.sleep(1.2)
        self.gp("P1", "press-menu")
        s1, s2 = self.both_menus(0)
        check(s2["pausedBy"] is not None, f"P2's menu names the host ({s2['pausedBy']!r})")
        s2 = self.gp("P2", "resume-click")
        s2, _ = until("P2 shows the arming text", 1.5, armed_text("P2"))
        check(s2["where"] == 2 and s2["armed"] and s2["resumeText"] == ARM, f"P2 (not the pauser) is armed, the menu stays ({s2['where']}, {s2['resumeText']!r})")
        self.gp("P2", "resume-click")   # within the debounce: still one click
        time.sleep(0.4)
        s2 = self.gp("P2", "resume-click")
        check(s2["where"] == 2, f"P2's second click does not resume yet ({s2['where']})")
        time.sleep(0.4)
        self.gp("P2", "resume-click")
        self.both_closed("P2's three clicks on the host's pause")
        time.sleep(1.2)
        self.gp("P1", "press-menu")
        self.wait_gp("P1's menu", "P1", lambda s: s["where"] == 2 and s["owner"] == 0)
        self.gp("P1", "resume-click")
        self.both_closed("the host's own pause: one click")

        self.step(8)
        time.sleep(1.2)
        self.gp("P2", "press-menu")
        self.both_menus(1)
        s1 = self.gp("P1", "settings")
        check(s1["where"] == 1, f"P1 is in Settings ({s1['where']})")
        self.gp("P2", "resume-click")
        time.sleep(0.4)
        self.gp("P2", "resume-click")
        time.sleep(0.4)
        self.gp("P2", "resume-click")
        time.sleep(1.5)
        s1, s2 = self.gp("P1"), self.gp("P2")
        check(s1["where"] == 1 and s2["where"] == 2 and s1["status"] != "InGame", f"both resume clicks wait: P1 stays in Settings, P2's menu stays ({s1['where']}, {s2['where']})")
        self.gp("P1", "back")
        self.both_closed("back at P1's top page")
        time.sleep(1.2)
        self.gp("P1", "press-menu")
        self.both_menus(0)
        self.gp("P2", "settings")
        self.gp("P1", "resume-click")
        self.gp("P1", "resume-click") if self.gp("P1")["where"] == 2 else None
        time.sleep(1.5)
        s2 = self.gp("P2")
        check(s2["where"] == 1, f"P2 stays in its Settings after the host resumed ({s2['where']})")
        self.gp("P2", "back")
        self.wait_gp("P2's menu closes at its top page", "P2", lambda s: s["where"] == 0 and s["status"] == "InGame")

        self.step(9)
        time.sleep(1.2)
        s2 = self.gp("P2", "direct-enter")
        check(s2["where"] == 0, f"EnterPauseMenu on P2 opens no menu there ({s2['where']})")
        s1, s2 = self.both_menus(1)
        top = s2["top"]
        s2 = self.gp("P2", "direct-enter")
        check(s2["top"] == top, f"a second EnterPauseMenu stacks nothing ({top} -> {s2['top']})")
        self.gp("P2", "resume-click")
        self.both_closed("P2's click")

        self.step(10)
        time.sleep(1.2)
        self.gp("P1", "press-menu")
        self.both_menus(0)
        time.sleep(1.2)
        self.gp("P2", "press-menu")   # P2's own menu is up: a press is a resume click, never a second pause
        time.sleep(1.0)
        s1 = self.gp("P1")
        check(s1["owner"] == 0 and s1["where"] == 2, f"P1's pause keeps its owner ({s1['owner']})")
        self.gp("P1", "resume-click")
        self.both_closed("P1 resumes")
        self.step(11)
        time.sleep(1.2)
        self.gp("P2", "press-menu")
        self.both_menus(1)
        q = self.gp("P2", "quit")
        check(q["joined"] and q["board"], f"Main Menu alone does not leave: it asks first ({q['joined']}, {q['board']})")
        self.wait_gp("P2's quit question asks to leave", "P2", lambda s: bool(s.get("askedWith")) and not s["askedWith"].startswith("none"))
        y = self.gp("P2", "confirm-quit")
        check(not y["joined"], "Yes leaves the session")
        self.wait_level("P2 back at the menu", "P2", lambda lv: not lv.get("board"), 30)
        s1 = self.gp("P1")
        check(s1["board"] and s1["where"] == 2, f"P1 is still in its level with its menu ({s1['where']})")
        # The pauser left: the pause is the host's now, its menu looks as the game's own and one click resumes.
        until("P1's menu no longer names the one who left", 3, lambda: (lambda s: (None if not s.get("pausedBy") else repr(s.get("pausedBy")), s))(self.gp("P1")))
        self.gp("P1", "resume-click")
        self.wait_gp("P1 resumed with one click and plays on", "P1", lambda s: s["where"] == 0 and s["status"] == "InGame", 6)
        speed_after = self.gp("P2")["gameSpeed"]
        check(abs(speed_after - speed_before) < 0.001, f"P2's saved game speed is unchanged ({speed_before} -> {speed_after})")
        f = self.level("P1").get("mirror") or {}
        check(not f.get("hostMismatches"), f"no sync mismatch on the host ({f.get('hostMismatches')})")
        self.soft("to menu", lambda: self.call("P1", "to-menu", timeout_s=40))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "shared-pause-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            SharedPause(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SHARED PAUSE RUN PASSED" if finished and clean else "SHARED PAUSE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
