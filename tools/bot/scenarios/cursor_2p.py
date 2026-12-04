"""Seeing each other: both copies see the other's pointer, name and held plant, shovel and glove on level 2.

  py -I tools/bot/scenarios/cursor_2p.py [--allow-others] [--min-free-gb N]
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
base.STEPS = {1: "launch", 2: "level 2 together", 3: "pointers", 4: "held things", 5: "leave"}
SUNFLOWER, PEASHOOTER = 1, 0


class Cursor(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def sees(self, c, label, who, x, y, item, ghost):
        def probe():
            got = self.call(c, "cursors").get("cursors") or []
            hit = next((k for k in got if k["name"] == who), None)
            ok = hit and abs(hit["x"] - x) < 0.15 and abs(hit["y"] - y) < 0.15 and hit["item"] == item and hit["ghost"] == ghost
            return (None if ok else str(got), hit)
        v, _ = until(f"{label}: {c} sees {who} at ({x},{y}) holding {item}", 8, probe)
        return v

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

        self.step(3)
        self.call("P1", "point", x=-1.0, y=1.0)
        self.call("P2", "point", x=2.0, y=-1.0)
        self.sees("P2", "pointer", "Alice", -1.0, 1.0, "None", False)
        self.sees("P1", "pointer", "Bob", 2.0, -1.0, "None", False)
        self.soft("shot", lambda: self.shots("pointers"))

        self.step(4)
        self.call("P1", "set-sun", sun=1000)
        k = self.card("P2", PEASHOOTER)
        until("P2 card ready", 40, lambda: (None if (lambda c: c["cd"] >= c["fullCd"])(self.card("P2", PEASHOOTER)) else "cooling", None))
        self.click("P2", k["x"], k["y"], wait=0.8)
        self.call("P2", "point", x=0.5, y=0.0)
        self.sees("P1", "held plant", "Bob", 0.5, 0.0, "Plant", True)
        k = self.card("P1", SUNFLOWER)
        self.click("P1", k["x"], k["y"], wait=0.8)
        self.call("P1", "point", x=-2.0, y=-2.0)
        self.sees("P2", "held plant", "Alice", -2.0, -2.0, "Plant", True)
        self.soft("shot", lambda: self.shots("holding-plants"))
        self.click("P2", 0.5, 0.0, wait=1.0)   # P2 plants; its hand is empty again
        self.call("P2", "point", x=1.0, y=0.5)
        self.sees("P1", "after planting", "Bob", 1.0, 0.5, "None", False)
        b = self.call("P2", "bank")
        self.click("P2", b["shovelX"], b["shovelY"], wait=0.8)
        self.call("P2", "point", x=1.5, y=-1.5)
        self.sees("P1", "shovel", "Bob", 1.5, -1.5, "Shovel", True)
        self.soft("shot", lambda: self.shots("shovel"))
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), "no sync mismatch and nothing failed to build")

        self.step(5)
        self.call("P2", "leave")
        until("Bob's pointer is gone", 6, lambda: (None if not self.call("P1", "cursors").get("cursors") else "still there", None))
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "cursor-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Cursor(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("CURSOR RUN PASSED" if finished and clean else "CURSOR RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
