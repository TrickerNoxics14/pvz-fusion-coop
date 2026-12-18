"""Co-op menus, goals 11-13 (2026-12-10): leave and lobby notices. P1 hosts, P2 is the friend.
  1  launch P1 and P2, names, session; probe Zuma on P1 (what its Back must call; printed, not asserted)
  2  goal 11: P2 leaves on purpose mid-level: P1 never freezes, shows "<P2> left."; P2 rejoins and gets its cards back
  3  goal 11 control: P2's connection dies without a Bye: P1 waits and freezes; Continue without releases it
  4  goal 12: the level ends, then the host goes: P2's lobby says "Lost connection to the host." (not "The level is over.")
  5  goal 13: P1 in Zuma (and Parallel Spacetime when FUSIONMP_NEWPVZ=1): P2 reads the "playing a level alone" line; it clears when
     P1 is back, P1 is free (a scripted join is accepted), and a real level afterwards still reaches both card screens
Nothing is launched by this file's unit check; the run needs the two test copies.

  py -I tools/bot/scenarios/leave_notices_2p.py [--allow-others] [--min-free-gb N]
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
util = mir.util
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
PEASHOOTER, SUNFLOWER = 0, 1
STEPS = {
    1: "launch P1 and P2, session; probe Zuma on P1",
    2: "P2 leaves on purpose mid-level: P1 keeps running and shows the notice; P2 rejoins with its cards",
    3: "P2's connection dies with no Bye: P1 waits and freezes; Continue without releases it",
    4: "the host goes: P2's lobby says Lost connection to the host, not the stale level text",
    5: "P1 in Zuma / Parallel Spacetime: P2 reads the playing-alone line; it clears; a real level still works",
}
base.STEPS = STEPS
LOST = "Lost connection to the host."


class LeaveNotices(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def waiting(self):
        return self.call("P1", "waiting")

    def name_of(self, c, pid):
        for p in self.bots[c].status().get("players") or []:
            if p["id"] == pid:
                return p["name"]
        raise Failure(f"{c} has no player {pid} in its list")

    def lobby_line(self, c="P2"):
        return util.lobby_status(self.bots[c].status())

    def start_level(self):
        """Card screen to Let's Rock on both copies (P2 picks a Peashooter)."""
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=SUNFLOWER, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 40)
        self.call("P1", "timescale", value=1.0)

    def bank(self, c):
        return sorted(k["type"] for k in self.call(c, "bank").get("cards") or [] if k)

    def new_session(self):
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)

    def run(self, min_free_gb, allow_others=False):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.build_hash = self.bots["P1"].status().get("buildHash")
        self.new_session()
        host = self.name_of("P1", 0)
        friend = self.name_of("P1", 1)
        self.call("P1", "lobby-close")
        # probe: what Zuma looks like from outside, and whether its Back also fires EnterMainMenu (the answer goes to the log)
        self.call("P1", "zuma")
        time.sleep(2.0)
        say(f"      probe: in Zuma P1 stack {self.call('P1', 'menu-stack').get('layers')}, level {self.level('P1').get('board')}")
        self.soft("shot", lambda: self.shots("zuma-probe"))
        say(f"      probe: zuma-back {self.call('P1', 'zuma-back')}")
        time.sleep(2.0)
        say(f"      probe: after Back P1 stack {self.call('P1', 'menu-stack').get('layers')}; waiting {self.waiting()}")
        until("P1 is free again after the probe", 10, lambda: (None if not self.waiting().get("inLevel") else "host still in a level", None))

        self.step(2)
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.start_level()
        before = self.bank("P2")
        say(f"      P2's bank before leaving: {before}")
        self.call("P2", "leave")
        t0 = time.time()
        until("P1 shows the notice", 5, lambda: (lambda w: (None if w.get("notice") == f"{friend} left." else str(w), w))(self.waiting()))
        while time.time() - t0 < 3.0:
            w = self.waiting()
            check(not w["for"] and w["timeScale"] > 0, f"P1 is never frozen after a deliberate leave ({w})")
            time.sleep(0.25)
        self.soft("shot", lambda: self.shots("left-notice"))
        until("the notice hides itself", 8, lambda: (lambda w: (None if not w.get("notice") else str(w), w))(self.waiting()))
        self.join("P2")
        self.wait_level("P2 gets the level again", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 90)
        check(self.bank("P2") == before, f"P2's cards came back ({self.bank('P2')} vs {before})")
        self.call("P2", "start")
        self.wait_level("P2 mirrors again", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 40)
        until("P1 runs", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))

        self.step(3)
        self.call("P2", "drop-link")
        until("P1 waits for the lost friend and freezes", 15, lambda: (lambda w: (None if w["for"] == [friend] and w["timeScale"] == 0 else str(w), w))(self.waiting()))
        check(not self.waiting().get("notice"), "no 'left' notice for a lost connection")
        self.soft("shot", lambda: self.shots("lost-wait"))
        self.call("P1", "continue-without")
        until("P1 runs again", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))
        self.call("P2", "leave")   # the dead link on P2 is cleared before anything joins again
        self.call("P1", "to-menu", timeout_s=40)

        self.step(4)
        self.call("P1", "leave")
        self.call("P2", "leave")
        self.new_session()
        self.call("P2", "lobby-open")
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.start_level()
        self.call("P1", "force-win")
        self.call("P1", "to-menu", timeout_s=40)
        until("P2's lobby says the level is over", 15, lambda: (None if self.lobby_line() == "The level is over." else f"lobby: {self.lobby_line()!r}", None))
        self.call("P1", "leave")   # the host's session closes: friends get the Bye
        until("P2's lobby says the host was lost", 8, lambda: (None if self.lobby_line() == LOST else f"lobby: {self.lobby_line()!r}", None))
        self.soft("shot", lambda: self.shots("host-lost"))
        self.call("P2", "leave")

        self.step(5)
        self.new_session()
        self.call("P2", "lobby-open")
        self.call("P1", "lobby-close")
        solo = f"{host} is playing a level alone. You'll be back here when it ends."
        kinds = [("zuma", lambda: self.call("P1", "zuma"), lambda: self.call("P1", "zuma-back"))]
        if os.environ.get("FUSIONMP_NEWPVZ") == "1":
            kinds.append(("spacetime", lambda: self.call("P1", "newpvz", op="open"), lambda: self.call("P1", "to-menu", timeout_s=40)))
        else:
            say("      (FUSIONMP_NEWPVZ is not 1: the Parallel Spacetime half is skipped)")
        for name, go, back in kinds:
            go()
            until(f"P2 reads the playing-alone line ({name})", 8, lambda: (None if self.lobby_line() == solo else f"lobby: {self.lobby_line()!r}", None))
            self.soft("shot", lambda: self.shots(name + "-solo"))
            back()
            until(f"P2's line clears ({name})", 8, lambda: (None if "playing a level alone" not in (self.lobby_line() or "") else "still showing", None))
            until(f"P1 is free again ({name})", 8, lambda: (None if not self.waiting().get("inLevel") else "host still in a level", None))
            late = fakepeer.LevelBot("127.0.0.1", lvl.PORT, self.build_hash, "Joiner", lvl.PASSWORD, unlocked=list(range(50)), picks=[])
            late.start()
            try:
                time.sleep(2.0)
                check(late.refused is None, f"a scripted join after {name} is not refused")
            finally:
                late.stop()
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 reaches the card screen of a real level afterwards", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.wait_level("P1 on the card screen", "P1", lambda v: v.get("onCardScreen"), 30)
        self.soft("shot", lambda: self.shots("after-solo-real-level"))
        self.call("P1", "to-menu", timeout_s=40)
        self.wait_level("P2 left the level", "P2", lambda v: not v.get("board"), 40)
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "leave-notices-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            LeaveNotices(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("LEAVE NOTICES RUN PASSED" if finished and clean else "LEAVE NOTICES RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
