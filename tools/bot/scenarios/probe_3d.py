"""Stage 3d probe (host only, one copy): what the game does for a Wall-nut on a Super Machine Nut, the shovel on a stacked
cell (Pumpkin over a Peashooter), and un-fusing a fused plant. Records only; injected clicks into the copy's own Input.

  py -I tools/bot/scenarios/probe_3d.py [--allow-others] [--out-dir DIR]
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
PEASHOOTER, WALLNUT, PUMPKIN, SUPER_MACHINE_NUT = 0, 3, 24, 1151

STEPS = {
    1: "snapshot the owner save, launch P1 alone, name",
    2: "P1 hosts alone; level 2; picks Peashooter and Wall-nut; start; sun 3000",
    3: "Super Machine Nut at row 1 col 1 (test plant); P1 clicks its Wall-nut card and that cell",
    4: "stacked cell: Peashooter then Pumpkin at row 3 col 2; the shovel twice",
    5: "un-fuse: two Peashooters fused at row 4 col 5; the game's DisassemblePlant",
    6: "back to the menu",
}
base.STEPS = STEPS


class Probe(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def cell(self, row, col, label):
        c = self.call("P1", "cell", row=row, col=col)
        say(f"      {label}: cell {row},{col} = {[(p['type'], p['name'], p['hp']) for p in c.get('plants') or [] if p]} dropped={c.get('droppedCards')} sun={c.get('sun')}")
        return c

    def run(self, min_free_gb, allow_others=False):
        say(); say(f"--- step 1: {STEPS[1]}")
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P1 on the card screen", "P1", lambda lv: lv.get("onCardScreen"), 60)
        for t in (PEASHOOTER, WALLNUT):
            say(f"      P1 pick {t}: {self.call('P1', 'pick', plant=t, extra=False)}")
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        self.call("P1", "set-sun", sun=3000)

        self.step(3)
        say(f"      test plant: {self.call('P1', 'plant', type=SUPER_MACHINE_NUT, row=1, col=1, free=1)}")
        time.sleep(0.5)
        self.cell(1, 1, "before")
        k = self.card("P1", WALLNUT)
        say(f"      Wall-nut card before: cd {k['cd']}/{k['fullCd']}")
        self.click("P1", k["x"], k["y"], wait=0.6)
        self.click("P1", COL_X(1), ROW_Y(1), wait=1.0)
        self.cell(1, 1, "after the Wall-nut click")
        k = self.card("P1", WALLNUT)
        say(f"      Wall-nut card after: cd {k['cd']}/{k['fullCd']}")
        self.dump("supermachinenut")
        self.soft("shots", lambda: self.shots("supermachinenut"))

        self.step(4)
        say(f"      {self.call('P1', 'plant', type=PEASHOOTER, row=3, col=2, free=1)}")
        say(f"      {self.call('P1', 'plant', type=PUMPKIN, row=3, col=2, free=1)}")
        time.sleep(0.5)
        self.cell(3, 2, "stacked")
        self.soft("shots", lambda: self.shots("stacked"))
        for i in (1, 2):
            b = self.call("P1", "bank")
            self.click("P1", b["shovelX"], b["shovelY"], wait=0.6)
            self.click("P1", COL_X(2), ROW_Y(3), wait=1.0)
            self.cell(3, 2, f"after shovel {i}")
        self.dump("stacked")

        self.step(5)
        say(f"      {self.call('P1', 'plant', type=PEASHOOTER, row=4, col=5, free=1)}")
        time.sleep(0.3)
        say(f"      {self.call('P1', 'plant', type=PEASHOOTER, row=4, col=5, free=0)}")
        time.sleep(0.5)
        self.cell(4, 5, "fused")
        say(f"      disassemble: {self.soft('disassemble', lambda: self.call('P1', 'disassemble', row=4, col=5))}")
        time.sleep(1.0)
        self.cell(4, 5, "after un-fuse")
        self.dump("unfuse")
        self.soft("shots", lambda: self.shots("unfuse"))

        self.step(6)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)
        self.mark("probe 3d finished")
        time.sleep(0.5)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Stage 3d probe (P1 alone, records only).")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    COPIES[:] = ["P1"]   # one copy: the same list object every scenario module and base use
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "probe3d-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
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
