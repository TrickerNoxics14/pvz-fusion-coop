"""Each rule challenge is played to its trophy with a friend in the session (zombies are cleared by a test command),
and the friend's test save must have the level afterwards.

  py -I tools/bot/scenarios/wins_2p.py [--only 38,66] [--allow-others]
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
LEVELS = [26, 25, 38, 42, 43, 47, 49, 66, 107, 161, 125, 126, 141, 148, 164, 171]


def done(c, n):
    return bool(probe_win.read(clg.save_dir(c))["playerData.json"]["clgLevelCompleted"][n])


class Wins(clg.Challenges):
    def one(self, n):
        row = {"n": n, "already": [done(c, n) for c in COPIES]}
        check(not any(row["already"]), f"{n} not completed yet in the test saves")
        self.enter(n, row)
        time.sleep(1.5)
        self.call("P1", "timescale", value=8.0)
        start = time.monotonic()
        while not self.call("P1", "lawn").get("prizes"):
            status = self.level("P1").get("gameStatus")
            if time.monotonic() - start > 300 or status != "InGame":
                self.shots(f"{n}-no-trophy")
                lawn = self.call("P1", "lawn")
                raise Failure(f"no trophy after {int(time.monotonic() - start)} s ({status}, zombies {len(lawn.get('zombies') or [])})")
            self.soft("kill", lambda: self.call("P1", "kill-zombies"))
            time.sleep(1.0)
        self.call("P1", "timescale", value=1.0)
        time.sleep(4)
        row["seconds"] = int(time.monotonic() - start)
        prize = self.call("P1", "lawn")["prizes"][0]
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        until("the host's save has the level", 20, lambda: (None if done("P1", n) else "not yet", None))
        until("the friend's save has the level", 20, lambda: (None if done("P2", n) else "not yet", None))
        time.sleep(4)
        self.shots(f"{n}-won")
        return {"n": n, "seconds": row["seconds"]}


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--only")
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    todo = LEVELS if args.only is None else [int(x) for x in args.only.split(",") if x]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "wins-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    base.STEPS = {1: "launch", 2: "wins"}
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
            Wins(out_dir).run(todo, None, args.allow_others, [])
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
        say("WINS RUN PASSED" if finished and clean else "WINS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
