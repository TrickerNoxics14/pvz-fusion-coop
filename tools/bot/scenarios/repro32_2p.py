"""Replay of the owner's last moments before a crash (2026-12-04): Adventure 32, the plantings from the log in order,
ending with the friend's Cactus at row 1 column 1, several times over with the game running fast.

  py -I tools/bot/scenarios/repro32_2p.py [--allow-others]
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
# (type, row, col) in the order they happened
PLANTS = [(1, 2, 1), (1, 3, 1), (256, 2, 1), (10, 3, 0), (1, 2, 1), (1, 3, 1), (256, 4, 2), (16, 2, 0), (21, 1, 1)]


class Repro(clg.Challenges):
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
        for attempt in range(1, 4):
            self.call("P1", "enter-level", type=0, number=32, timeout_s=60)
            self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 90)
            time.sleep(1.5)
            for t in (1, 256):
                self.soft("pick", lambda t=t: self.call("P1", "pick", plant=t, extra=False))
            for t in (21, 10):
                self.soft("pick", lambda t=t: self.call("P2", "pick", plant=t, extra=False))
            self.call("P2", "start")
            time.sleep(1.0)
            self.call("P1", "start")
            self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
            self.call("P1", "timescale", value=2.0)
            for round_ in range(6):
                self.call("P1", "set-sun", sun=5000)
                for t, r, c in PLANTS:
                    self.soft("plant", lambda t=t, r=r, c=c: self.call("P1", "plant", type=t, row=r, col=c))
                    time.sleep(0.4)
                    self.level("P1"), self.level("P2")   # fails when a copy is gone
                for r in range(6):
                    self.soft("clear", lambda r=r: self.call("P1", "plant", type=901, row=r, col=5))
                time.sleep(4)
                say(f"      attempt {attempt} round {round_}: P1 {self.level('P1').get('gameStatus')}, P2 {self.level('P2').get('gameStatus')}")
                if self.level("P1").get("gameStatus") != "InGame":
                    break
            self.shots(f"attempt{attempt}")
            self.call("P1", "timescale", value=1.0)
            self.call("P1", "to-menu")
            time.sleep(4)
        say("NO CRASH in 3 attempts")


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "repro32-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Repro(out_dir).go(args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("REPRO RUN FINISHED" if finished and clean else "REPRO RUN STOPPED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
