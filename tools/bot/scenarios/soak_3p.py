"""Endurance run: a host and two friends play night pool levels back to back, planting all the time, while each game's
memory is noted after every level. Stops at the first copy that stops answering and says which.

  py -I tools/bot/scenarios/soak_3p.py [--minutes 30] [--allow-others]
"""
import argparse
import datetime
import os
import random
import shutil
import signal
import subprocess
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
LEVELS = [32, 31, 33, 34, 35, 30]   # 36 is a conveyor level: no card screen
PICKS = {"P1": (1, 256), "P2": (21, 10), "P3": (0, 16)}


def memory():
    """Private memory of each running test copy, in MB."""
    cmd = "Get-Process PlantsVsZombiesRH -ErrorAction SilentlyContinue | Where-Object Path -like 'C:\\Games\\PvZF_MP\\*' | ForEach-Object { (Split-Path (Split-Path $_.Path) -Leaf) + ' ' + [int]($_.PrivateMemorySize64/1MB) + ' ' + $_.HandleCount }"
    out = subprocess.run(["pwsh", "-NoProfile", "-Command", cmd], capture_output=True, text=True, timeout=60).stdout
    return {l.split()[0]: (int(l.split()[1]), int(l.split()[2])) for l in out.splitlines() if len(l.split()) == 3}


class Soak(clg.Challenges):
    def friend_click(self, c):
        cards = [k for k in self.call(c, "bank").get("cards") or [] if k and k["cd"] >= k["fullCd"]]
        if not cards:
            return
        k = random.choice(cards)
        self.call(c, "fake-click", x=k["x"], y=k["y"])
        time.sleep(0.35)
        self.call(c, "fake-click", x=float(play.COL_X(random.randint(0, 5))), y=float(play.ROW_Y(random.choice((0, 1, 2, 3)))))
        time.sleep(0.2)

    def one(self, n, number):
        self.call("P1", "enter-level", type=0, number=number, timeout_s=90)
        for c in COPIES[1:]:
            self.wait_level(f"{c} on the card screen", c, lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 120)
        time.sleep(1.0)
        for c in COPIES:
            for t in PICKS[c]:
                try:
                    self.call(c, "pick", plant=t, extra=False)
                except Exception:  # noqa: BLE001
                    pass
        for c in COPIES[1:]:
            self.call(c, "start")
            time.sleep(0.5)
        time.sleep(1.0)
        self.call("P1", "start")
        time.sleep(1.0)
        if self.level("P1").get("onCardScreen"):
            try:
                self.call("P1", "start")   # the second press starts without someone not ready
            except Exception:  # noqa: BLE001
                pass
        self.wait_level("P1 runs", "P1", lambda v: v.get("gameStatus") == "InGame", 60)
        for c in COPIES[1:]:
            self.wait_level(f"{c} mirrors", c, lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 90)
        self.call("P1", "timescale", value=2.0)
        end = time.monotonic() + 75
        while time.monotonic() < end and self.level("P1").get("gameStatus") == "InGame":
            self.call("P1", "set-sun", sun=3000)
            for c in COPIES[1:]:
                self.friend_click(c)
            for _ in range(2):
                try:
                    self.call("P1", "plant", type=random.choice((1, 21, 256, 10, 16, 2, 3, 0, 901)), row=random.randint(0, 5), col=random.randint(0, 6))
                except Exception as e:  # noqa: BLE001
                    if "pipe" in str(e).lower():
                        raise
            if random.random() < 0.15:
                self.call("P1", "kill-zombies")
        self.shots(f"{n}-L{number}")
        start = time.monotonic()
        while self.level("P1").get("gameStatus") == "InGame" and not self.call("P1", "lawn").get("prizes") and time.monotonic() - start < 150:
            self.call("P1", "timescale", value=8.0)
            self.call("P1", "kill-zombies")
            time.sleep(1.0)
        self.call("P1", "timescale", value=1.0)
        outcome = self.level("P1").get("gameStatus")
        prizes = self.call("P1", "lawn").get("prizes")
        if prizes:
            time.sleep(3)
            self.call("P1", "fake-click", x=prizes[0]["x"], y=prizes[0]["y"])
            time.sleep(6)
            outcome = "won"
        sync = {c: (self.level(c).get("mirror") or {}).get("mismatchesSent") for c in COPIES[1:]}
        self.call("P1", "to-menu")
        time.sleep(4)
        return outcome, sync

    def go(self, minutes, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES), "-MinFreeGB", "8") + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S * 2, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        for c in COPIES[1:]:
            self.join(c)
        self.wait_session("all three in", COPIES, 20)
        for c in COPIES:
            self.soft("close lobby", lambda c=c: self.call(c, "lobby-close"))
        say(f"MEM start {memory()}")
        end, n = time.monotonic() + minutes * 60, 0
        while time.monotonic() < end:
            number = LEVELS[n % len(LEVELS)]
            n += 1
            try:
                outcome, sync = self.one(n, number)
            except Exception as e:  # noqa: BLE001
                say(f"SOAK level {n} (1-{number}) STOPPED: {str(e)[:300]}")
                say(f"MEM at the stop {memory()}")
                raise
            say(f"SOAK level {n} (adventure {number}): {outcome}, sync mismatches {sync}, MEM {memory()}")
        say(f"RESULT {n} levels played, no copy stopped")


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--minutes", type=float, default=30)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    COPIES[:] = ["P1", "P2", "P3"]
    lvl.NAMES["P3"] = "Carol"
    out_dir = os.path.join(base.ROOT, "scenario-runs", "soak-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace", line_buffering=True)
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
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
            Soak(out_dir).go(args.minutes, args.allow_others)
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
        say("SOAK RUN FINISHED" if finished and clean else "SOAK RUN STOPPED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
