"""Plant animation check (owner 2026-12-03: "The animation for the plants when they shoot are not very polished nor
proper"): P1 hosts level 2 with the 15 plants of mirror_2p; once zombies are on the lawn, both copies record every
plant's Animator state every frame (anim-trace) for a few seconds while a burst of screenshots is taken. The traces are
written to the run folder and compared by tools/bot/anim_compare.py.

  py -I tools/bot/scenarios/anim_2p.py [--seconds N] [--allow-others] [--out-dir DIR]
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
import mirror_2p as mir  # noqa: E402

lvl, base = mir.lvl, mir.base
COPIES = mir.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure

STEPS = {
    1: "snapshot the owner save, launch P1 and P2, names, lobbies",
    2: "P1 hosts, P2 joins; P1 enters level 2; P2 readies; P1 starts",
    3: "P1 plants 15 plants by bot; P2 shows them",
    4: "zombies on the lawn: record both copies' plant animations every frame, with a burst of screenshots",
    5: "back to the menu",
}
base.STEPS = STEPS


class Anim(mir.Scenario):
    def burst(self, n, gap_s):
        folder = os.path.join(self.out, "burst")
        os.makedirs(folder, exist_ok=True)
        for i in range(n):
            for c in COPIES:
                self.bots[c].call("screenshot", path=os.path.join(folder, f"{i:02d}-{c}.png"))
            time.sleep(gap_s)

    def run(self, min_free_gb, seconds, allow_others=False):
        say(); say(f"--- step 1: {STEPS[1]}")
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.bots["P1"].call("host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.bots["P1"].call("lobby-close")
        self.bots["P1"].call("enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        self.bots["P2"].call("start")
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 5)
        self.bots["P1"].call("start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 20)

        self.step(3)
        for t, r, c in mir.PLANTS:
            got = self.bots["P1"].call("plant", type=t, row=r, col=c)
            check(got.get("made"), f"P1 planted type {t} at row {r} col {c} ({got.get('made')})")
        until("P2 shows P1's plants", 3, lambda: (None if mir.counts(self.bots["P2"].call("lawn"))["plants"] >= len(mir.PLANTS) else "not yet", None))

        self.step(4)
        until("two zombies on the lawn (peashooters shooting)", 90,
              lambda: (None if mir.counts(self.bots["P1"].call("lawn"))["zombies"] >= 2 else "not yet", None))
        for c in COPIES:
            self.bots[c].call("anim-trace", seconds=seconds, path=os.path.join(self.out, f"trace-{c}.tsv"))
        # Both copies capture at the same moments of the host's clock (a plain burst takes P1 then P2, apart in time).
        start = int(self.bots["P1"].call("host-time")["hostMs"]) + 1500
        for c in COPIES:
            self.bots[c].call("shots-at", startHostMs=start, count=14, gapMs=60, dir=os.path.join(self.out, "sync", c))
        time.sleep(seconds + 1)
        for c in COPIES:
            p = os.path.join(self.out, f"trace-{c}.tsv")
            until(f"{c} trace written", 10, lambda p=p: (None if os.path.isfile(p) else "not yet", None))
        say("      traces: " + ", ".join(f"trace-{c}.tsv" for c in COPIES))

        self.step(5)
        self.to_menu_both()
        self.assert_isolated(COPIES)
        self.mark("anim run finished")
        time.sleep(0.5)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Plant animation trace (2 real copies).")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--seconds", type=int, default=8)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "anim-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say(f"REFUSED: {base.DIRTY_FLAG} exists; run launch.ps1 -Kill and owner-save.ps1 -Compare first.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    passed, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Anim(out_dir).run(args.min_free_gb, args.seconds, args.allow_others)
            passed = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:  # noqa: BLE001
            say(f"FAIL: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("ANIM RUN OK" if passed and clean else "ANIM RUN FAILED")
    return 0 if passed and clean else 1


if __name__ == "__main__":
    sys.exit(main())
