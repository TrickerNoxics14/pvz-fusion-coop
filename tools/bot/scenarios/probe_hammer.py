"""Stage 3f probe (one copy): enter a challenge level as a host, record what it is (flags, library, cards, status) and
screenshot it over time. Records only.

  py -I tools/bot/scenarios/probe_hammer.py [--number 123] [--type 1] [--allow-others]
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
say, Failure = base.say, base.Failure
base.STEPS = {1: "probe"}
COL_X, ROW_Y = play.COL_X, play.ROW_Y
args_number = 123


class Probe(play.Play):
    def record(self, label):
        d = {}
        for what in ("level", "bank", "lawn"):
            try:
                d[what] = self.call("P1", what)
            except Exception as e:  # noqa: BLE001
                d[what] = {"error": str(e)}
        with open(os.path.join(self.out, f"rec-{label}.json"), "w", encoding="utf-8") as f:
            json.dump(d, f, indent=1, default=str)
        lv, bank, lawn = d["level"], d["bank"], d["lawn"]
        say(f"      {label}: status {lv.get('gameStatus')} cardScreen {lv.get('onCardScreen')} library {lv.get('library')} "
            f"sun {bank.get('sun')} cards {[(c['type'], c['cost']) for c in bank.get('cards') or [] if c]} "
            f"zombies {len(lawn.get('zombies') or [])} plants {len(lawn.get('plants') or [])} gridItems {len(lawn.get('gridItems') or [])}")
        self.soft("shot", lambda: self.shots(label))

    def probe(self, level_type, number, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.call("P1", "lobby-close")
        self.soft("enter", lambda: say(f"      enter: {self.call('P1', 'enter-level', type=level_type, number=number, timeout_s=60)}"))
        time.sleep(3)
        self.record("start")
        self.soft("screenshot", lambda: say(f"      shot: {self.call('P1', 'screenshot', path=os.path.join(self.out, 'hammer-start.png'))}"))
        if args_number == 163:
            for i, col in enumerate((8, 7, 6)):
                b = self.call("P1", "bank")
                k = [q for q in b.get("cards") or [] if q]
                if not k:
                    break
                k = k[i % len(k)]
                say(f"      zombie card {k['type']} cost {k['cost']} cd {k['cd']}/{k['fullCd']} sun {b.get('sun')}")
                self.click("P1", k["x"], k["y"], wait=0.6)
                self.click("P1", COL_X(col), ROW_Y(i), wait=1.0)
                self.record(f"placed{i}")
        for i in range(0 if args_number == 163 else 12):
            zs = [z for z in self.call("P1", "lawn").get("zombies") or [] if z.get("status") != "Dying" and (z.get("health") or 0) > 0]
            if self.level("P1").get("gameStatus") != "InGame":
                break
            if zs:
                z = min(zs, key=lambda q: q.get("x", 99))
                say(f"      click zombie type {z.get('type')} at ({z.get('x')}, {z.get('y')}) hp {z.get('health')} armor {z.get('armor1')}")
                b = self.call("P1", "bank")
                say(f"      hammer cd {b.get('hammerCd')}/{b.get('hammerFullCd')} avail {b.get('hammerAvailable')} sun {b.get('sun')}")
                if "hammerX" in b:
                    self.click("P1", b["hammerX"], b["hammerY"], wait=0.4)
                    z = min((q for q in self.call("P1", "lawn").get("zombies") or [] if q.get("health", 0) > 0), key=lambda q: q.get("x", 99), default=z)
                self.click("P1", z["x"], z["y"] + 0.3, wait=0.6)
            else:
                time.sleep(1)
        self.record("after-clicks")
        self.soft("screenshot", lambda: say(f"      shot: {self.call('P1', 'screenshot', path=os.path.join(self.out, 'hammer-after.png'))}"))
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(["P1"])


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--type", type=int, default=1)
    ap.add_argument("--number", type=int, default=123)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    global args_number
    args_number = args.number
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", f"probehammer{args.type}_{args.number}-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Probe(out_dir).probe(args.type, args.number, args.allow_others)
            finished = True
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
