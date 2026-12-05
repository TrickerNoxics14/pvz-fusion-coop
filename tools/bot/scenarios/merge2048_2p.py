"""2048 together: the friend slides the shared board; both see the same plants.

  py -I tools/bot/scenarios/merge2048_2p.py [--allow-others]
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
import challenge_2p as clg  # noqa: E402

play, mir, lvl, base = clg.play, clg.mir, clg.lvl, clg.base
COPIES = clg.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
LEVEL = 135


class Merge(clg.Challenges):
    def pieces(self, c):
        return sorted((p["row"], p["col"], p["type"]) for p in self.play(c).get("plants") or [])

    def agree(self, label):
        until(label, 8, lambda: (None if self.pieces("P1") == self.pieces("P2") else f"{self.pieces('P1')} / {self.pieces('P2')}", None))

    def go(self, allow_others):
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
        time.sleep(4)
        say(f"      plants {self.pieces('P1')}")
        check(self.pieces("P1"), "the level started with plants")
        self.agree("the same plants on both")
        self.shots("start")
        changed = 0
        ways = ((0, -1), (-1, 0), (0, 1), (1, 0))
        for i in range(1, 41):
            if self.level("P1").get("gameStatus") != "InGame":
                break
            rows, cols = ways[i % 4]
            before = self.pieces("P1")
            self.call("P2", "steer", rows=rows, columns=cols)
            time.sleep(1.6)
            changed += self.pieces("P1") != before
            self.soft("kill", lambda: self.call("P1", "kill-zombies"))
            self.agree(f"slide {i}: both boards agree")
            if i in (1, 2, 10, 20, 40):
                self.shots(f"slide{i:02d}")
        say(f"      end: slides that changed the board {changed}, status {self.level('P1').get('gameStatus')}, plants {self.pieces('P1')}")
        check(changed >= 3, "the friend's slides move the host's board")
        say(f"      replies {self.play('P2').get('replies')}")
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")
        # Four taps at once: each must reach the host in turn, none lost.
        ok0 = (self.play("P2").get("replies") or {}).get("Ok", 0)
        for rows, cols in ways:
            self.call("P2", "steer", rows=rows, columns=cols)
        until("all four taps accepted", 8, lambda: (None if (self.play("P2").get("replies") or {}).get("Ok", 0) - ok0 == 4 else f"{self.play('P2').get('replies')}", None))
        self.agree("after fast taps: both boards agree")
        # Play the waves out to the trophy.
        self.call("P1", "timescale", value=4.0)
        end = time.time() + 420
        while time.time() < end and self.level("P1").get("gameStatus") == "InGame" and not self.call("P1", "lawn").get("prizes"):
            self.soft("kill", lambda: self.call("P1", "kill-zombies"))
            time.sleep(1.0)
        trophy = bool(self.call("P1", "lawn").get("prizes"))
        time.sleep(2)
        say(f"      trophy: host {trophy}, friend {bool(self.call('P2', 'lawn').get('prizes'))}, status {self.level('P1').get('gameStatus')}/{self.level('P2').get('gameStatus')}")
        check(trophy, "2048 can be finished to the trophy")
        self.shots("end")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "2048-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Merge(out_dir).go(args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("2048 RUN PASSED" if finished and clean else "2048 RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
