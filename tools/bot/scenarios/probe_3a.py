"""Milestone 3a probe run (plan Task 1, research m3-mirror.md section 11): records, never asserts on mirror behaviour.

  py -I tools/bot/scenarios/probe_3a.py [--min-free-gb N] [--out-dir DIR] [--seconds N]

P1 hosts level 2 and plants by bot, P2 watches. Every 10 s both lawns (`lawn`) and level states (`level`) go to
lawn-<t>.json; screenshots at a few points. At the end P2 tries the free-set create (probe 3) while still in the
level, then both go back to the menu and P2's lawn is listed once more. Cleanup (kill, log merge, owner save compare)
always runs. The findings are read from the JSON files and the merged logs by hand.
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
import mirror_2p as mir  # noqa: E402

lvl, base = mir.lvl, mir.base
COPIES = mir.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure

STEPS = {
    1: "snapshot the owner save, launch P1 and P2, names, lobbies",
    2: "P1 hosts, P2 joins; P1 enters level 2; P2 readies; P1 starts",
    3: "P1 plants by bot",
    4: "record both lawns every 10 s",
    5: "P2 tries the free-set create (probe 3)",
    6: "back to the menu; P2's lawn once more",
}
base.STEPS = STEPS


class Probe(mir.Scenario):
    def step(self, n):
        say()
        say(f"--- step {n}: {STEPS[n]}")
        self.mark(f"step {n}: {STEPS[n]}")

    def dump(self, label):
        rec = {"t": label}
        for c in COPIES:
            for what in ("lawn", "level"):
                try:
                    rec[c + "." + what] = self.bots[c].call(what, timeout_s=30)
                except Exception as e:  # noqa: BLE001 - recorded, the run goes on
                    rec[c + "." + what] = {"error": str(e)}
        with open(os.path.join(self.out, f"lawn-{label}.json"), "w", encoding="utf-8") as f:
            json.dump(rec, f, indent=1, default=str)
        c1, c2 = (mir.counts(rec[c + ".lawn"]) if "error" not in rec[c + ".lawn"] else {} for c in COPIES)
        say(f"      {label}: P1 {c1}  P2 {c2}")
        return rec

    def soft(self, what, fn):
        try:
            return fn()
        except Exception as e:  # noqa: BLE001
            say(f"      (probe step failed, recorded) {what}: {e}")
            return None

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
        self.dump("lobby")
        self.bots["P1"].call("lobby-close")
        self.bots["P1"].call("enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        self.dump("cards")
        self.bots["P2"].call("start")
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 5)
        self.bots["P1"].call("start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        self.soft("P2 mirrors", lambda: self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 20))
        self.dump("000s")
        self.soft("shots", lambda: self.shots("start"))

        self.step(3)
        for t, r, c in mir.PLANTS:
            got = self.soft(f"plant {t} r{r} c{c}", lambda t=t, r=r, c=c: self.bots["P1"].call("plant", type=t, row=r, col=c))
            say(f"      plant type {t} row {r} col {c}: {got}")
        time.sleep(1)
        self.dump("planted")
        self.soft("shots", lambda: self.shots("planted"))

        self.step(4)
        start = time.monotonic()
        shots_at = {s: f"{s:03d}s" for s in range(20, seconds, 20)}   # the owner asked for many screenshots
        shots_at[seconds] = "end"
        while time.monotonic() - start < seconds:
            time.sleep(10)
            el = int(time.monotonic() - start)
            rec = self.dump(f"{el:03d}s")
            for s in sorted(list(shots_at)):
                if el >= s:
                    self.soft("shots", lambda s=s: self.shots(shots_at.pop(s)))
            lv1 = rec.get("P1.level") or {}
            if lv1.get("gameStatus") not in (None, "InGame"):
                say(f"      P1's level ended ({lv1.get('gameStatus')})")
                break

        self.step(5)
        for kind, typ, row, col in (("plant", 0, 4, 8), ("zombie", 0, 0, 0)):
            got = self.soft(f"test spawn {kind}", lambda kind=kind, typ=typ, row=row, col=col:
                            self.bots["P2"].call("mirror-test-spawn", kind=kind, type=typ, row=row, col=col, x=9.0))
            say(f"      P2 mirror-test-spawn {kind}: {got}")
        time.sleep(2)
        self.dump("testspawn")
        self.soft("shots", lambda: self.shots("testspawn"))

        self.step(6)
        self.soft("to menu", self.to_menu_both)
        time.sleep(2)
        self.dump("menu")
        self.assert_isolated(COPIES)
        self.mark("probe run finished")
        time.sleep(0.5)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Milestone 3a probe run (2 real copies, records only).")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--seconds", type=int, default=150)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "probe3a-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say(f"REFUSED: {base.DIRTY_FLAG} exists; run launch.ps1 -Kill and owner-save.ps1 -Compare first.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Probe(out_dir).run(args.min_free_gb, args.seconds, args.allow_others)
            finished = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("PROBE RUN FINISHED" if finished and clean else "PROBE RUN STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
