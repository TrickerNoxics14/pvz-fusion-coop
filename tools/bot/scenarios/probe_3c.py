"""Fusion probe (3c): how a local fusion click runs on the host, and whether the plain SetPlant call fuses on an occupied
cell. Records only; injected clicks into the copy's own Input (the owner's mouse is not used).

  py -I tools/bot/scenarios/probe_3c.py [--allow-others] [--out-dir DIR]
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
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
COL_X, ROW_Y = play.COL_X, play.ROW_Y

STEPS = {
    1: "snapshot the owner save, launch P1 and P2, names, lobbies",
    2: "P1 hosts, P2 joins; level 2; the game's recipes among P1's library; P1 picks a fusing pair",
    3: "P1 plants the first plant by click at row 2 col 1",
    4: "P1 clicks the second plant's card and the same cell (a local fusion)",
    5: "the plain SetPlant call: first plant at row 3 col 2, then the second through SetPlant (not free)",
    6: "back to the menu",
}
base.STEPS = STEPS


class Probe(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def run(self, min_free_gb, allow_others=False):
        say(); say(f"--- step 1: {STEPS[1]}")
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        solo = "P2" not in COPIES
        if not solo:
            self.join("P2")
            self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        p1 = self.wait_level("P1 on the card screen", "P1", lambda lv: lv.get("onCardScreen"), 60)
        if not solo:
            self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        lib1 = [int(x) for x in p1.get("library") or []]
        say(f"      P1 library: {lib1}")
        rec = self.call("P1", "recipes", types=",".join(str(x) for x in lib1)).get("recipes") or []
        with open(os.path.join(self.out, "recipes.json"), "w", encoding="utf-8") as f:
            json.dump(rec, f, indent=1)
        say(f"      recipes among them: {[(r['a'], r['b'], r['c'], r['name'], r['any'], r['ordered']) for r in rec]}")
        pair = next((r for r in rec if r["a"] != r["b"]), None) or (rec[0] if rec else None)
        if pair is None:
            raise Failure("no fusion recipe among P1's library in level 2")
        self.a, self.b = pair["a"], pair["b"]
        for t in sorted({self.a, self.b}):
            say(f"      P1 pick {t}: {self.call('P1', 'pick', plant=t, extra=False)}")
        if self.a == self.b:
            say(f"      P1 pick {self.a} extra: {self.soft('pick', lambda: self.call('P1', 'pick', plant=self.a, extra=True))}")
        if not solo:
            lib2 = [int(x) for x in (self.call('P2', 'level').get('library') or [])]
            other = next((x for x in lib2 if x not in (self.a, self.b)), None)
            if other is not None:
                say(f"      P2 pick {other}: {self.call('P2', 'pick', plant=other, extra=False)}")
            self.call("P2", "start")
            self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 5)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        if not solo:
            self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 20)
        self.call("P1", "set-sun", sun=2000)

        self.step(3)
        k = self.card("P1", self.a)
        self.click("P1", k["x"], k["y"], wait=0.6)
        self.click("P1", COL_X(1), ROW_Y(2), wait=0.8)
        say(f"      cell 2,1 on P1: {self.friend_plants(None, 2, 1)}")
        self.dump("first-planted")

        self.step(4)
        until(f"P1's card {self.b} ready", 20, lambda: (None if (lambda c: c['cd'] >= c['fullCd'])(self.card('P1', self.b)) else "cooling", None))
        k = self.card("P1", self.b)
        self.click("P1", k["x"], k["y"], wait=0.6)
        self.click("P1", COL_X(1), ROW_Y(2), wait=1.2)
        at = self.friend_plants(None, 2, 1)
        say(f"      cell 2,1 on P1 after the fusion click: {at}")
        time.sleep(1.0)
        if not solo:
            say(f"      cell 2,1 on P2: {[q for q in self.play('P2').get('plants') or [] if q['row'] == 2 and q['col'] == 1]}")
        self.dump("fused-click")
        self.soft("shots", lambda: self.shots("fused-click"))

        self.step(5)
        say(f"      SetPlant {self.a} at 3,2 (free): {self.call('P1', 'plant', type=self.a, row=3, col=2, free=1)}")
        time.sleep(0.5)
        say(f"      SetPlant {self.b} at 3,2 (not free): {self.call('P1', 'plant', type=self.b, row=3, col=2, free=0)}")
        time.sleep(1.0)
        say(f"      cell 3,2 on P1: {self.friend_plants(None, 3, 2)}")
        if not solo:
            say(f"      cell 3,2 on P2: {[q for q in self.play('P2').get('plants') or [] if q['row'] == 3 and q['col'] == 2]}")
        self.dump("fused-setplant")
        self.soft("shots", lambda: self.shots("fused-setplant"))
        if not solo:
            say(f"      P2 createsSkipped {self.call('P2', 'lawn').get('createsSkipped')}")

        self.step(6)
        self.soft("to menu", self.to_menu_both)
        self.assert_isolated(COPIES)
        self.mark("probe 3c finished")
        time.sleep(0.5)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Fusion probe (2 real copies, records only).")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--host-only", action="store_true", help="P1 alone (when memory allows only one copy)")
    args = ap.parse_args(argv)
    if args.host_only:
        COPIES[:] = ["P1"]   # the same list object every scenario module and base use
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "probe3c-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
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
            Probe(out_dir).run(args.min_free_gb, args.allow_others)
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
