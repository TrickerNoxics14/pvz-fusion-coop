"""Zombies vs Zombies together: the friend steers the shared zombie, places a zombie from a card, takes it over by
clicking it, and the level is then won.

  py -I tools/bot/scenarios/battle_2p.py [--allow-others]
"""
import argparse
import datetime
import os
import shutil
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import challenge_2p as clg  # noqa: E402
import probe_win  # noqa: E402

play, mir, lvl, base = clg.play, clg.mir, clg.lvl, clg.base
COPIES = clg.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
LEVEL = 133


class Battle(clg.Challenges):
    def side(self, c):
        return self.call(c, "battle")

    def mine(self, c):
        return sorted((z["type"], z["row"]) for z in self.side(c)["zombies"] if z["mine"])

    def go(self, allow_others, before):
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=1, number=LEVEL, timeout_s=60)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        time.sleep(3)
        say(f"      start P1 {self.side('P1')}")
        say(f"      start P2 {self.side('P2')}")
        check(self.mine("P1") == self.mine("P2") and self.mine("P1"), f"your side matches ({self.mine('P1')}/{self.mine('P2')})")
        self.shots("start")

        at = lambda c: self.side(c)["controlled"]
        start = at("P1")
        n0 = self.reply_count()
        check(self.call("P2", "steer", rows=1, columns=0).get("sent") is True, "P2 steered down")
        until("a reply", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        time.sleep(1.5)
        moved = at("P1")
        check(moved["y"] < start["y"] - 0.5, f"the shared zombie moved down on the host ({start} -> {moved})")
        until("and on P2", 6, lambda: (None if any(z["mine"] and abs(z["y"] - moved["y"]) < 0.6 for z in self.side("P2")["zombies"]) else str(self.side("P2")["zombies"]), None))

        self.call("P1", "set-sun", sun=2000)
        time.sleep(1.0)
        cards = [k for k in self.call("P2", "bank")["cards"] if k]
        check(bool(cards), "P2 has zombie cards")
        n0, count = self.reply_count(), len(self.mine("P1"))
        card = cards[1]   # a different kind from the starting zombie: taking over the same kind does nothing
        self.click("P2", card["x"], card["y"], wait=0.6)
        self.click("P2", play.COL_X(3), play.ROW_Y(3), wait=0.8)
        until("the host's reply", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        until("P2's zombie on your side on the host", 6, lambda: (None if len(self.mine("P1")) > count else str(self.side("P1")["zombies"]), None))
        until("and on P2, on your side", 6, lambda: (None if self.mine("P1") == self.mine("P2") else f"{self.mine('P1')}/{self.mine('P2')}", None))
        self.call("P1", "timescale", value=0.0)
        time.sleep(1.5)
        self.shots("placed")

        # Take over the placed zombie by clicking it.
        now = at("P1")
        other = next(z for z in self.side("P2")["zombies"] if z["mine"] and z["type"] != now["type"])
        n0 = self.reply_count()
        for lift in (0.4, 0.8, 1.1, 0.1):   # the zombie's body stands above its feet
            self.click("P2", other["x"], other["y"] + lift, wait=0.8)
            if self.reply_count() > n0:
                say(f"      the click landed {lift} above the feet of {other}")
                break
        until("the host's reply to the click", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        self.call("P1", "timescale", value=1.0)
        time.sleep(1.5)
        say(f"      replies {self.play('P2').get('replies')}; controlled {now} -> {at('P1')}")
        self.shots("taken")
        check(at("P1")["type"] == other["type"], f"the shared zombie took the clicked zombie's form ({now} -> {at('P1')})")
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")

        self.call("P1", "timescale", value=6.0)
        t0 = time.monotonic()
        while not self.call("P1", "lawn").get("prizes"):
            if time.monotonic() - t0 > 200 or self.level("P1").get("gameStatus") != "InGame":
                say(f"      NO TROPHY after {int(time.monotonic() - t0)} s ({self.level('P1').get('gameStatus')})")
                self.shots("no-trophy")
                return
            self.soft("kill", lambda: self.call("P1", "kill-zombies"))
            time.sleep(1.0)
        self.call("P1", "timescale", value=1.0)
        time.sleep(4)
        prize = self.call("P1", "lawn")["prizes"][0]
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        done = lambda c: bool(probe_win.read(clg.save_dir(c))["playerData.json"]["clgLevelCompleted"][LEVEL])
        until("both saves have the level", 20, lambda: (None if done("P1") and done("P2") else f"{done('P1')}/{done('P2')}", None))
        say("      WON, saved for both")


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "battle-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    kept = {c: os.path.join(out_dir, "kept-save-" + c) for c in COPIES}
    for c in COPIES:
        shutil.copytree(clg.save_dir(c), kept[c])
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Battle(out_dir).go(args.allow_others, None)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
            for c in COPIES:
                for folder, _, files in os.walk(kept[c]):
                    for f in files:
                        src = os.path.join(folder, f)
                        shutil.copy2(src, os.path.join(clg.save_dir(c), os.path.relpath(src, kept[c])))
        say("BATTLE RUN PASSED" if finished and clean else "BATTLE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
