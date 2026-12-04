"""Rewards design probe: one copy, no session, wins an Adventure level and compares its test save before the level,
before the trophy click and after it. Only the test copy's own save folder is read.

  py -I tools/bot/scenarios/probe_win.py [--level N] [--allow-others]
"""
import argparse
import datetime
import json
import os
import shutil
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
SAVE = os.path.join(base.ROOT, "P1", "UserData", "FusionMP", "TestSave")


def read(dir_):
    out = {}
    for d, _, files in os.walk(dir_):
        for f in files:
            p = os.path.join(d, f)
            rel = os.path.relpath(p, dir_)
            try:
                with open(p, encoding="utf-8-sig") as h:
                    out[rel] = json.load(h)
            except Exception:  # noqa: BLE001
                out[rel] = "bytes %d" % os.path.getsize(p)
    return out


def diff(a, b, path, out):
    if type(a) is type(b) and isinstance(a, dict):
        for k in sorted(set(a) | set(b)):
            diff(a.get(k), b.get(k), f"{path}.{k}", out)
    elif type(a) is type(b) and isinstance(a, list) and len(a) == len(b):
        for i, (x, y) in enumerate(zip(a, b)):
            diff(x, y, f"{path}[{i}]", out)
    elif a != b:
        out.append(f"{path}: {json.dumps(a, ensure_ascii=False)[:150]} -> {json.dumps(b, ensure_ascii=False)[:150]}")


class Win(pl.Level):
    def snap(self, name):
        dst = os.path.join(self.out, "save-" + name)
        shutil.copytree(SAVE, dst)
        return read(dst)

    def changes(self, label, a, b):
        out = []
        diff(a, b, "", out)
        say(f"CHANGES {label}: {len(out)}")
        for line in out[:80]:
            say("CHANGE " + line)

    def win(self, level, minutes, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        start_save = self.snap("0-menu")
        self.call("P1", "enter-level", type=0, number=level, timeout_s=60)
        self.wait_level("P1 on the card screen", "P1", lambda lv: lv.get("onCardScreen"), 60)
        for t in (0, 3, 2):
            self.soft(f"pick {t}", lambda t=t: self.call("P1", "pick", plant=t, extra=False))
        self.call("P1", "start")
        self.wait_level("level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 25)
        cells = [(r, c) for c in (0, 1, 3, 4, 5, 2, 6) for r in range(5)]
        start, i, prize = time.monotonic(), 0, None
        while time.monotonic() - start < minutes * 60:
            self.call("P1", "set-sun", sun=3000)
            r, c = cells[i % len(cells)]
            i += 1
            self.soft("plant", lambda r=r, c=c: self.call("P1", "plant", type=0, row=r, col=c))
            lawn = self.call("P1", "lawn")
            if lawn.get("prizes"):
                break
            if self.level("P1").get("gameStatus") != "InGame":
                raise Failure(f"the level ended without a trophy: {self.level('P1').get('gameStatus')}")
            time.sleep(0.8)
        time.sleep(4)
        prize = (self.call("P1", "lawn").get("prizes") or [None])[0]
        if not prize:
            raise Failure("no trophy appeared in time")
        say(f"TROPHY {prize} after {time.monotonic() - start:.0f} s")
        before = self.snap("1-trophy-down")
        self.call("P1", "screenshot", path=os.path.join(self.out, "trophy.png"))
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        time.sleep(10)
        say(f"AFTER CLICK prizes {self.call('P1', 'lawn').get('prizes')} status {self.level('P1').get('gameStatus')}")
        self.call("P1", "screenshot", path=os.path.join(self.out, "after.png"))
        after = self.snap("2-after-click")
        self.changes("during the level", start_save, before)
        self.changes("by the trophy click", before, after)
        self.assert_isolated(["P1"])


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--level", type=int, default=11)
    ap.add_argument("--minutes", type=float, default=6)
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--min-free-gb", type=float)
    args = ap.parse_args(argv)
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", f"win{args.level}-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Win(out_dir).win(args.level, args.minutes, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("WIN PROBE FINISHED" if finished and clean else "WIN PROBE STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
