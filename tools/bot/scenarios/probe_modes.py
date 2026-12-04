"""Challenge and Puzzle probe: one copy loads every level of both menus and records its rules.

  py -I tools/bot/scenarios/probe_modes.py [--allow-others]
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
import play_level as pl  # noqa: E402

mir, base, COPIES = pl.mir, pl.base, pl.COPIES
say, Failure = base.say, base.Failure

FLAG = [13, 14, 15, 16, 17, 18, 26, 27, 33, 57, 68, 87]
MINI = [25, 28, 29, 30, 34, 37, 38, 42, 43, 44, 47, 49, 58, 59, 62, 63, 65, 66, 67, 77, 78, 82, 99, 100, 107, 116, 117, 118,
        123, 125, 126, 127, 131, 132, 133, 135, 137, 139, 141, 142, 144, 146, 147, 148, 150, 156, 157, 158, 160, 161, 163,
        164, 165, 166, 171, 178, 185, 186, 187, 188, 190, 193]
POT = [102, 103, 115, 122, 175, 176, 177]
UNLOCK = [7, 10, 19, 22, 31, 32, 54, 55, 74, 75, 128, 162]
LEVELS = ([(1, n, "flag") for n in FLAG] + [(1, n, "mini") for n in MINI] + [(1, n, "pot") for n in POT]
          + [(1, n, "unlock") for n in UNLOCK] + [(2, n, "puzzle") for n in range(1, 11)])


class Modes(pl.Level):
    todo = LEVELS
    survival = False

    def probe(self, todo, results):
        for kind, n, group in todo:
            row = {"type": kind, "n": n, "group": group}
            try:
                self.call("P1", "enter-level", type=kind, number=n, timeout_s=45)
                time.sleep(1.5)
                row["info"] = self.call("P1", "level-info")
                row["level"] = self.level("P1")
                bank = self.call("P1", "bank")
                row["cards"] = len([c for c in bank.get("cards") or [] if c])
                lawn = self.call("P1", "lawn")
                row["lawn"] = {k: len(v) for k, v in lawn.items() if isinstance(v, list)}
                self.call("P1", "screenshot", path=os.path.join(self.out, f"{kind}-{n}.png"))
            except Exception as e:  # noqa: BLE001
                row["error"] = str(e)[:200]
            results.append(row)
            with open(os.path.join(self.out, "modes.json"), "w", encoding="utf-8") as f:
                json.dump(results, f, ensure_ascii=False)
            i = row.get("info") or {}
            tags = [k for k, v in (i.get("flags") or {}).items() if v]
            say(f"MODE {kind}-{n} {group} cards={row.get('cards')} status={i.get('status')} tags={tags} {row.get('error', '')}")
            try:
                self.call("P1", "to-menu")
                time.sleep(1.0)
            except Exception as e:  # noqa: BLE001
                say(f"MODE stuck after {kind}-{n}: {e}")
                return len(results)
        return len(results)

    def run(self, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S * 2, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.soft("close lobby", lambda: self.call("P1", "lobby-close"))
        results = []
        if self.survival:
            data = self.call("P1", "levels", type=3)
            say("SURVIVAL " + json.dumps([(l["n"], l.get("name"), l.get("class")) for l in data["levels"]], ensure_ascii=False))
            self.todo = [(3, n, "survival") for n in (1, 2, 3, 4, 5, 6, 7, 9, 10, 13, 14, 17, 18, 19, 20, 23, 27, 28, 29, 33, 39)]
        self.probe(self.todo, results)
        say(f"RESULT probed {len(results)} of {len(LEVELS)}")
        self.assert_isolated(["P1"])


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--puzzle", action="store_true", help="only the puzzle levels")
    ap.add_argument("--survival", action="store_true", help="list the survival levels and load each")
    args = ap.parse_args(argv)
    if args.puzzle:
        Modes.todo = [l for l in LEVELS if l[0] == 2]
    Modes.survival = args.survival
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "modes-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Modes(out_dir).run(args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("MODES PROBE FINISHED" if finished and clean else "MODES PROBE STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
