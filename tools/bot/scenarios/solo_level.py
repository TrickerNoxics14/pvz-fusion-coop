"""One copy, no session: plays a level with bot-planted Peashooters until it is won, ends, or the copy stops answering.
With FUSIONMP_BARE=1 in the environment the copy has only save isolation and the bot (no multiplayer or probe hooks).

  py -I tools/bot/scenarios/solo_level.py --level N [--allow-others]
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


class Solo(pl.Level):
    def solo(self, level, minutes, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "enter-level", type=0, number=level, timeout_s=60)
        self.wait_level("P1 on the card screen", "P1", lambda lv: lv.get("onCardScreen"), 60)
        for t in (0, 3, 2):
            self.soft(f"pick {t}", lambda t=t: self.call("P1", "pick", plant=t, extra=False))
        self.call("P1", "start")
        self.wait_level("level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 25)
        start = time.monotonic()
        result = "time up"
        i = 0
        cells = [(r, c) for c in (0, 1, 3, 4, 5, 2, 6) for r in range(5)]
        while time.monotonic() - start < minutes * 60:
            try:
                self.call("P1", "set-sun", sun=3000)
                r, c = cells[i % len(cells)]
                i += 1
                self.soft("plant", lambda r=r, c=c: self.call("P1", "plant", type=0, row=r, col=c))
                lawn = self.call("P1", "lawn")
                status = self.level("P1").get("gameStatus")
            except Exception as e:  # noqa: BLE001
                result = f"FROZE or stopped answering: {e}"
                break
            if lawn.get("prizes"):
                result = "won"
                break
            if status != "InGame":
                result = f"ended: {status}"
                break
            time.sleep(1.0)
        say(f"RESULT solo level {level}: {result} after {time.monotonic() - start:.0f} s")
        self.assert_isolated(["P1"]) if not result.startswith("FROZE") else None


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--level", type=int, required=True)
    ap.add_argument("--minutes", type=float, default=4)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", f"solo{args.level}-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Solo(out_dir).solo(args.level, args.minutes, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SOLO RUN FINISHED" if finished and clean else "SOLO RUN STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
