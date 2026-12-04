"""Conveyor belt minigames together: the belt is shared in turns, the friend plants a belt card by clicking, the lawns
agree, and the level is then cleared to its trophy and checked in both test saves.

  py -I tools/bot/scenarios/minigames_2p.py [--only 65,147] [--allow-others]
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
import conveyor_2p as belt  # noqa: E402
import challenge_2p as clg  # noqa: E402
import probe_win  # noqa: E402

play, mir, lvl, base = clg.play, clg.mir, clg.lvl, clg.base
COPIES = clg.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
LEVELS = [65, 147, 67, 132, 142, 146, 99]   # 77 and 144 are boss fights: solo
BeltBase = next(v for v in vars(belt).values() if isinstance(v, type) and v.__module__ == belt.__name__ and issubclass(v, play.Play))


class Minigames(BeltBase):
    def one(self, n):
        row = {"n": n}
        self.used_spots = set()
        self.call("P1", "enter-level", type=1, number=n, timeout_s=60)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        self.call("P1", "timescale", value=1.0)
        until("a card each", 60, lambda: (None if (self.deal().get("0") or []) and (self.friend() or []) else str(self.deal()), None))
        self.belts_match("start")
        self.shots(f"{n}-start")
        used, plant = self.plant_friend_card()
        row["planted"] = plant
        time.sleep(3)
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        row["sync"] = [f.get("mismatchesSent"), h.get("hostMismatches"), f.get("failedCreates")]
        check(not any(row["sync"]), f"no sync mismatch {row['sync']}")
        self.shots(f"{n}-planted")
        # Clear to the trophy.
        self.call("P1", "timescale", value=8.0)
        start = time.monotonic()
        while not self.call("P1", "lawn").get("prizes"):
            status = self.level("P1").get("gameStatus")
            if time.monotonic() - start > 150 or status != "InGame":
                row["win"] = f"no trophy after {int(time.monotonic() - start)} s ({status})"
                self.shots(f"{n}-no-trophy")
                self.call("P1", "timescale", value=1.0)
                return row
            try:
                self.call("P1", "kill-zombies")
            except Exception:  # noqa: BLE001
                pass
            time.sleep(1.0)
        self.call("P1", "timescale", value=1.0)
        time.sleep(4)
        prize = self.call("P1", "lawn")["prizes"][0]
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        done = lambda c: bool(probe_win.read(clg.save_dir(c))["playerData.json"]["clgLevelCompleted"][n])
        until("both saves have the level", 20, lambda: (None if done("P1") and done("P2") else f"{done('P1')}/{done('P2')}", None))
        row["win"] = "saved for both"
        time.sleep(3)
        return row

    def leave_level(self):
        self.call("P1", "to-menu")
        self.wait_level("P2 back in the lobby", "P2", lambda v: v.get("phase") not in ("Picking", "Started"), 30)
        time.sleep(3)

    def go(self, todo, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        failed = []
        for n in todo:
            try:
                say(f"MINI {n} OK {self.one(n)}")
            except Exception as e:  # noqa: BLE001
                failed.append(n)
                say(f"MINI {n} FAILED {str(e)[:250]}")
                self.soft("shot", lambda: self.shots(f"{n}-failed"))
            self.leave_level()
        say(f"RESULT {len(todo) - len(failed)} of {len(todo)} passed; failed {failed}")
        self.assert_isolated(COPIES)
        check(not failed, "every minigame passed")


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--only")
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    todo = LEVELS if args.only is None else [int(x) for x in args.only.split(",") if x]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "mini-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    base.STEPS = {1: "launch", 2: "minigames"}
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
            Minigames(out_dir).go(todo, args.allow_others)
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
        say("MINI RUN PASSED" if finished and clean else "MINI RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
