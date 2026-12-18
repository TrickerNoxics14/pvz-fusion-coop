"""One copy: the Floating Pot's look on a pool level (grass and water, empty and with a Cattail), for screenshots.

  py -I tools/bot/scenarios/floatpot_look.py [--min-free-gb N] [--allow-others]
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
import play_level as pl  # noqa: E402

mir, base, COPIES = pl.mir, pl.base, pl.COPIES
say, Failure = base.say, base.Failure
FP, CATTAIL = 9126, 252


class Look(pl.Level):
    def look(self, min_free_gb, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "enter-level", type=0, number=21, timeout_s=60)
        time.sleep(6)
        for t in (27, 12, 0):
            self.soft(f"pick {t}", lambda t=t: self.call("P1", "pick", plant=t, extra=False))
        self.call("P1", "start")
        self.wait_level("level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 30)
        # Side by side with the game's own Flower Pot (27) on grass, for comparing size, centre and angle.
        for r, c, t in ((1, 3, FP), (1, 4, 27), (4, 4, 27), (4, 5, FP)):
            self.call("P1", "plant", type=t, row=r, col=c)
        self.call("P1", "kill-zombies")
        time.sleep(1.5)
        shot = os.path.join(self.out, "floating-pots.png")   # one copy: a plain screenshot (shots() combines several)
        self.call("P1", "screenshot", path=shot)
        time.sleep(1.0)
        shot2 = os.path.join(self.out, "floating-pots-later.png")   # half of the 2 s idle loop later
        self.call("P1", "screenshot", path=shot2)
        time.sleep(1.5)
        say(f"SHOT {shot} {shot2}")


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float, default=0)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "fplook-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Look(out_dir).look(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("LOOK FINISHED " + out_dir if finished and clean else "LOOK STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
