"""Milestone 3b probe run (plan Task 1): the host plants, collects sun and shovels through its own game's click path
(injected clicks: the copy's Input reports a mouse position and a press; the owner's mouse is not used), while the
play probe logs which game methods ran and what changed. Records both seed banks; never asserts on game behaviour.

  py -I tools/bot/scenarios/probe_3b.py [--allow-others] [--out-dir DIR]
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
    2: "P1 hosts, P2 joins; level 2; P1 picks Peashooter and Sunflower, P2 picks its own; start",
    3: "seed banks of both copies after Let's Rock (probe a), and again 3 s later (cooldown rate, probe f)",
    4: "P1 collects sky sun by clicks until it can pay a Peashooter (probe c)",
    5: "P1 picks the Peashooter card and clicks a lawn cell (probe d, e); cell checks (e, h)",
    6: "P1 picks the shovel and clicks the plant (probe b)",
    7: "back to the menu",
}
base.STEPS = STEPS
PEASHOOTER, SUNFLOWER = 0, 1
COL_X = lambda c: -4.88 + 1.355 * c      # from the 3a traces: columns at -4.88, -3.45, -2.10
ROW_Y = lambda r: 2.40 - 1.67 * r         # rows at 2.40, 0.73, -0.94, -2.61, -4.28


class Probe(mir.Scenario):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def rec(self, label, **extra):
        data = {"label": label, **extra}
        for c in COPIES:
            for what in ("bank", "lawn"):
                try:
                    data[c + "." + what] = self.bots[c].call(what, timeout_s=20)
                except Exception as e:  # noqa: BLE001
                    data[c + "." + what] = {"error": str(e)}
        with open(os.path.join(self.out, f"rec-{label}.json"), "w", encoding="utf-8") as f:
            json.dump(data, f, indent=1, default=str)
        b1 = data["P1.bank"]
        say(f"      {label}: P1 sun {b1.get('sun')} cards {[(c['type'], c['cost'], c['cd'], c['fullCd']) for c in (b1.get('cards') or []) if c]}")
        return data

    def soft(self, what, fn):
        try:
            return fn()
        except Exception as e:  # noqa: BLE001
            say(f"      (probe step failed, recorded) {what}: {e}")
            return None

    def click(self, c, x, y, wait=0.4):
        r = self.bots[c].call("fake-click", x=x, y=y)
        time.sleep(wait)
        return r

    def run(self, min_free_gb, allow_others=False):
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
        p2 = self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        lib2 = p2.get("library") or []
        for t in (PEASHOOTER, SUNFLOWER):
            say(f"      P1 pick {t}: {self.soft('pick', lambda t=t: self.bots['P1'].call('pick', plant=t, extra=False))}")
        other = next((x for x in lib2 if int(x) not in (PEASHOOTER, SUNFLOWER)), None)
        if other is not None:
            say(f"      P2 pick {other}: {self.soft('pick', lambda: self.bots['P2'].call('pick', plant=int(other), extra=False))}")
        self.bots["P2"].call("start")
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 5)
        self.bots["P1"].call("start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 20)

        self.step(3)
        self.rec("start")
        time.sleep(3)
        self.rec("start+3s")

        self.step(4)
        end = time.monotonic() + 60
        while time.monotonic() < end:
            bank = self.bots["P1"].call("bank")
            if bank.get("sun", 0) >= 100:
                break
            suns = self.bots["P1"].call("lawn").get("suns") or []
            if suns:
                s = suns[0]
                say(f"      clicking a sun at ({s['x']}, {s['y']}); sun before {bank.get('sun')}")
                self.click("P1", s["x"], s["y"], wait=1.5)
            else:
                time.sleep(1)
        self.rec("after-sun")
        self.soft("shots", lambda: self.shots("sun"))

        self.step(5)
        bank = self.bots["P1"].call("bank")
        card = next((c for c in bank.get("cards") or [] if c and c["type"] == PEASHOOTER), None)
        if card:
            self.click("P1", card["x"], card["y"], wait=0.6)
            self.rec("card-picked")
            self.click("P1", COL_X(1), ROW_Y(2), wait=0.8)
            self.rec("planted")
            self.soft("shots", lambda: self.shots("planted"))
        else:
            say("      no Peashooter card in P1's bank")
        for (r, c, t) in ((2, 1, PEASHOOTER), (2, 2, PEASHOOTER), (2, 1, 3), (2, 1, SUNFLOWER)):
            say(f"      CheckBox row {r} col {c} type {t}: {self.soft('checkbox', lambda r=r, c=c, t=t: self.bots['P1'].call('checkbox', row=r, col=c, type=t))}")

        self.step(6)
        bank = self.bots["P1"].call("bank")
        if "shovelX" in bank:
            self.click("P1", bank["shovelX"], bank["shovelY"], wait=0.6)
            self.rec("shovel-picked")
            self.click("P1", COL_X(1), ROW_Y(2), wait=1.0)
            self.rec("shoveled")
            self.soft("shots", lambda: self.shots("shoveled"))
        else:
            say("      no shovel found")

        self.step(7)
        self.soft("to menu", self.to_menu_both)
        self.assert_isolated(COPIES)
        self.mark("probe 3b finished")
        time.sleep(0.5)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Milestone 3b probe run (2 real copies, records only).")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "probe3b-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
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
