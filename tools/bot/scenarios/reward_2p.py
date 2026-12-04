"""Rewards: P2 plays level 10 (both copies' current level) with P1 and the team wins. P2's save must change only as a
solo win would. Both test copies' saves are put back afterwards.

  py -I tools/bot/scenarios/reward_2p.py [--allow-others] [--min-free-gb N]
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
import play_2p as play  # noqa: E402
import probe_win  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
LEVEL = 10
base.STEPS = {1: "launch", 2: "level 10 together", 3: "win", 4: "compare saves"}


def save_dir(c):
    return os.path.join(base.ROOT, c, "UserData", "FusionMP", "TestSave")


def changes(a, b):
    out = []
    probe_win.diff(a, b, "", out)
    return out


class Rewards(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def run(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        before = {c: probe_win.read(save_dir(c)) for c in COPIES}
        for c in COPIES:
            d = before[c]["playerData.json"]
            say(f"      {c} before: on level {d['advLevel']}, level {LEVEL} completed {d['advLevelCompleted'][LEVEL]}, money {d['theMoneyCount']}")
            check(d["advLevel"] == LEVEL and not d["advLevelCompleted"][LEVEL], f"{c}'s test save is on level {LEVEL}")
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=LEVEL, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        for t in (0, 3):
            self.soft(f"pick {t}", lambda t=t: self.call("P1", "pick", plant=t, extra=False))
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)

        self.step(3)
        cells = [(r, c) for c in (0, 1, 3, 4, 5, 2, 6) for r in range(5)]
        start, i = time.monotonic(), 0
        while not self.call("P1", "lawn").get("prizes"):
            if time.monotonic() - start > 360 or self.level("P1").get("gameStatus") != "InGame":
                raise Failure("no trophy")
            self.call("P1", "set-sun", sun=3000)
            r, c = cells[i % len(cells)]
            i += 1
            self.soft("plant", lambda r=r, c=c: self.call("P1", "plant", type=0, row=r, col=c))
            time.sleep(0.8)
        time.sleep(4)
        check(changes(before["P2"], probe_win.read(save_dir("P2"))) == [], "P2's save is untouched before the trophy is picked up")
        prize = self.call("P1", "lawn")["prizes"][0]
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        until("P2's save has the level", 15, lambda: (None if probe_win.read(save_dir("P2"))["playerData.json"]["advLevelCompleted"][LEVEL] else "not yet", None))
        time.sleep(6)
        self.soft("shot", lambda: self.shots("won"))
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        time.sleep(5)
        self.soft("shot", lambda: self.shots("lobby"))

        self.step(4)
        mine = {c: changes(before[c], probe_win.read(save_dir(c))) for c in COPIES}
        for c in COPIES:
            say(f"      {c} changes: {mine[c]}")
        want = [f".playerData.json.advLevel: {LEVEL} -> {LEVEL + 1}", f".playerData.json.advLevelCompleted[{LEVEL}]: false -> true"]
        check(mine["P2"] == want, "P2's save changed only: level 10 completed, now on level 11")
        check(mine["P1"] == want, "the host's own win wrote the same")
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "reward-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    kept = {c: os.path.join(out_dir, "kept-save-" + c) for c in COPIES}
    for c in COPIES:
        shutil.copytree(save_dir(c), kept[c])   # the test copies' saves, put back after the run
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Rewards(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
            for c in COPIES:
                for sub_, _, files in os.walk(kept[c]):
                    for f in files:
                        src = os.path.join(sub_, f)
                        shutil.copy2(src, os.path.join(save_dir(c), os.path.relpath(src, kept[c])))
        say("REWARD RUN PASSED" if finished and clean else "REWARD RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
