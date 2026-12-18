"""Frame-by-frame record of the co-op cursor (Replanted look, Legacy cursors off on P1) while Bob (P2) moves his
pointer like a mouse across lanes, then rests. Writes trace.json; prints a summary of jumps in the arrow and name.

  py -I tools/bot/scenarios/cursor_trace_2p.py [--allow-others] [--min-free-gb N]
"""
import argparse
import datetime
import json
import os
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import cursor_2p as c2  # noqa: E402

play, base, lvl, mir = c2.play, c2.base, c2.lvl, c2.mir
say, check, until, Failure = c2.say, c2.check, c2.until, c2.Failure
COPIES = c2.COPIES
SUNFLOWER, PEASHOOTER = c2.SUNFLOWER, c2.PEASHOOTER


class Trace(c2.Cursor):
    def run(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "lobby-set", legacyCursors=0)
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
        self.step(3)
        self.call("P2", "point", x=-2.0, y=1.0)
        time.sleep(3)
        self.call("P1", "cursor-trace", frames=12000)   # the game runs at ~1500 frames a second here
        # A mouse moving down across lanes then right: ~60 small steps, 30 ms apart.
        x, y = -2.0, 1.0
        for i in range(60):
            if i < 30:
                y -= 0.11
            else:
                x += 0.12
            self.call("P2", "point", x=round(x, 3), y=round(y, 3))
            time.sleep(0.03)
        time.sleep(3.0)   # at rest again: the arrow settles
        got = self.call("P1", "cursor-trace")
        frames = got.get("frames") or []
        path = os.path.join(self.out, "trace.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(frames, f, indent=0)
        say(f"TRACE {len(frames)} frames -> {path}")
        self.step(4)
        self.call("P2", "leave")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "ctrace-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Trace(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("TRACE RUN PASSED" if finished and clean else "TRACE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
