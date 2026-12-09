"""A friend's Pumpkin on a worn pumpkin and Sea-shroom on a sea-shroom plant, as the game's own click does them
(Mouse.TryRepairPlant / TryEatSeashroom). Level 36 session 2026-12-08: both were refused 38 times as Unsupported.

  py -I tools/bot/scenarios/specials_2p.py [--level 24] [--min-free-gb N]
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
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
SUNFLOWER, SEA_SHROOM, PUMPKIN, SEA_FUME = 1, 19, 24, 1291
RAISED = 25   # PlantStatus.Raised: what SeaFume.Eat sets

base.STEPS = {1: "launch", 2: "pool level together; P2 picks Pumpkin and Sea-shroom", 3: "Pumpkin on a worn pumpkin",
              4: "Sea-shroom on a Sea Fume", 5: "Pumpkin on a healthy pumpkin (card ready again)",
              6: "column rule: a repair also plants the other rows", 7: "mirror check, menu"}


class Specials(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}: {base.STEPS[n]}")

    def cell(self, c, row, col, label=""):
        v = self.call(c, "cell", row=row, col=col)
        plants = [p for p in v.get("plants") or [] if p]
        say(f"      {c} {label} cell {row},{col}: {[(p['name'], p['hp'], p.get('max'), p.get('status')) for p in plants]} sun={v.get('sun')}")
        return plants, v.get("sun")

    def spot(self, row, col):
        """Where to click this cell: just above the host's plant there (the cell is found from the mouse)."""
        objs = self.call("P1", "positions").get("objects") or []
        o = next((x for x in objs if x.get("kind") == "Plant" and x.get("row") == row and x.get("col") == col and "x" in x), None)
        if o is None:
            raise Failure(f"no host plant at {row},{col} to aim at")
        return o["x"], o["y"] + 0.4

    def ask(self, plant_type, row, col, expect):
        before = self.play("P2")
        n0 = sum((before.get("replies") or {}).values())
        r0 = (before.get("replies") or {}).get(expect, 0)
        x, y = self.spot(row, col)
        k = self.card("P2", plant_type)
        self.click("P2", k["x"], k["y"], wait=0.6)
        self.click("P2", x, y, wait=0.3)

        def probe():
            p = self.play("P2")
            n = sum((p.get("replies") or {}).values())
            return (None if n > n0 else "no reply yet", p)
        p, s = until(f"P2's reply to {plant_type} at {row},{col}", 10, probe)
        got = {a: b - (before.get("replies") or {}).get(a, 0) for a, b in (p.get("replies") or {}).items() if b != (before.get("replies") or {}).get(a, 0)}
        check((p.get("replies") or {}).get(expect, 0) == r0 + 1, f"the host answered {expect} (got {got}, text \"{p.get('lastText')}\", {s:.2f} s)")
        time.sleep(1.0)

    def run(self, level, min_free_gb, early=False):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        if early:
            # Start-up work 2026-12-08: Host and Join right away, before the menus are up, so they install the
            # multiplayer hooks still waiting (the forced path); the rest of the run checks they all work.
            for c, n in (("P1", "Alice"), ("P2", "Bob")):
                self.call(c, "setname", name=n)
            self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
            self.join("P2")
            self.wait_session("both in, joined before the menus were up", COPIES, 30)
            self.live = list(COPIES)
            for c in COPIES:
                until(f"{c} is on the main menu", 90, lambda c=c: ((None if self.bots[c].status().get("menuEntryInstalled") else "no menu yet"), None))
                st = self.bots[c].status()
                check(not st.get("failedPatches"), f"{c} has no failed patches ({st.get('failedPatches')})")
        else:
            self.setup()

        self.step(2)
        if not early:
            self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
            self.join("P2")
            self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=level, timeout_s=60)
        p2 = self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        lib = [int(x) for x in p2.get("library") or []]
        check(PUMPKIN in lib and SEA_SHROOM in lib, f"P2 can pick Pumpkin and Sea-shroom ({len(lib)} plants)")
        say(f"      P1 pick Sunflower: {self.call('P1', 'pick', plant=SUNFLOWER, extra=False)}")
        for t in (PUMPKIN, SEA_SHROOM):
            say(f"      P2 pick {t}: {self.call('P2', 'pick', plant=t, extra=False)}")
        time.sleep(1.0)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] != 0 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 40)
        self.call("P1", "set-sun", sun=3000)

        self.step(3)
        for row in (0, 1):
            say(f"      host Pumpkin at {row},3: {self.call('P1', 'plant', type=PUMPKIN, row=row, col=3, free=1)}")
        time.sleep(1.5)
        worn = self.call("P1", "hurt", row=1, col=3, type=PUMPKIN, hp=300)
        say(f"      worn: {worn.get('plants')}")
        time.sleep(1.0)
        before, sun0 = self.cell("P1", 1, 3, "before")
        self.cell("P2", 1, 3, "before")
        self.ask(PUMPKIN, 1, 3, "Ok")
        after, sun1 = self.cell("P1", 1, 3, "after")
        pk = [p for p in after if p["type"] == PUMPKIN]
        check(len(after) == len(before) and len(pk) == 1, "no new plant: the card repaired the pumpkin")
        check(pk[0]["hp"] == pk[0]["max"], f"the pumpkin is back to full health ({pk[0]['hp']}/{pk[0]['max']})")
        check(sun1 < sun0, f"the Pumpkin's cost was paid ({sun0} -> {sun1})")
        def friend_full():
            f, _ = self.cell("P2", 1, 3, "mirror")
            fp = [p for p in f if p["type"] == PUMPKIN]
            return (None if len(f) == len(after) and fp and fp[0]["hp"] == pk[0]["hp"] else str(f), None)
        until("P2 shows the same repaired pumpkin", 6, friend_full)
        self.soft("shots", lambda: self.shots("pumpkin-repaired"))

        self.step(4)
        say(f"      host Sea Fume at 2,4: {self.call('P1', 'plant', type=SEA_FUME, row=2, col=4, free=1)}")
        time.sleep(1.5)
        before, sun0 = self.cell("P1", 2, 4, "before")
        check(any(p["type"] == SEA_FUME for p in before), "the Sea Fume stands on the water")
        self.ask(SEA_SHROOM, 2, 4, "Ok")
        after, sun1 = self.cell("P1", 2, 4, "after")
        check(len(after) == len(before), "no new plant: the Sea Fume ate the Sea-shroom")
        sf = next(p for p in after if p["type"] == SEA_FUME)
        check(sf.get("status") == RAISED, f"the Sea Fume grew (status {sf.get('status')}, {RAISED} = Raised)")
        until("P2 shows no extra plant there", 6, lambda: (lambda f: (None if len(f) == len(after) else str(f), None))(self.cell("P2", 2, 4, "mirror")[0]))
        self.soft("shots", lambda: self.shots("seafume-ate"))

        self.step(5)
        fuse = self.fuses(PUMPKIN, PUMPKIN)
        say(f"      Pumpkin + Pumpkin recipe: {fuse}")
        def ready():
            k = self.card("P2", PUMPKIN)
            return (None if k["cd"] >= k["fullCd"] else f"cd {k['cd']}/{k['fullCd']}", None)
        until("P2's Pumpkin card is ready again", 90, ready)
        healthy, _ = self.cell("P1", 0, 3, "before")
        self.ask(PUMPKIN, 0, 3, "Ok" if fuse else "Occupied")
        after, _ = self.cell("P1", 0, 3, "after")
        if fuse:
            check(len(after) == 1 and after[0]["type"] == fuse, f"a healthy pumpkin fuses, as the game's own click does ({after})")
        else:
            check([p["name"] for p in after] == [p["name"] for p in healthy], "a healthy pumpkin is left alone")
        self.soft("shots", lambda: self.shots("pumpkin-healthy"))

        self.step(6)
        # Column 1: zombies reach column 6 by now and bite (run 4 read 3700 a second after the repair).
        say(f"      column rule on: {self.call('P1', 'column', on=1)}")
        say(f"      host Pumpkin at 1,1: {self.call('P1', 'plant', type=PUMPKIN, row=1, col=1, free=1)}")
        time.sleep(1.0)
        self.call("P1", "hurt", row=1, col=1, type=PUMPKIN, hp=300)
        until("P2's Pumpkin card is ready again", 90, lambda: (lambda k: (None if k["cd"] >= k["fullCd"] else f"cd {k['cd']}/{k['fullCd']}", None))(self.card("P2", PUMPKIN)))
        before = {r: self.cell("P1", r, 1, "before")[0] for r in range(6)}
        self.ask(PUMPKIN, 1, 1, "Ok")
        after = {r: self.cell("P1", r, 1, "after")[0] for r in range(6)}
        check([p["hp"] for p in after[1] if p["type"] == PUMPKIN] == [4000] and len(after[1]) == 1, f"the clicked pumpkin was repaired ({after[1]})")
        land = [r for r in range(6) if r != 1 and not before[r]]
        got = {r: [p["name"] for p in after[r]] for r in range(6) if r != 1}
        say(f"      other rows after: {got}")
        check(any(after[r] and after[r][0]["type"] == PUMPKIN for r in land), "the column rule planted Pumpkins in other rows too, as the game's own click does")
        check(not after[2] and not after[3], "none on the water rows (a Pumpkin needs land)")
        def same_column():
            a = {r: [p["type"] for p in self.cell("P1", r, 1, "host")[0]] for r in range(6)}
            b = {r: [p["type"] for p in self.cell("P2", r, 1, "friend")[0]] for r in range(6)}
            return (None if a == b else f"host {a} friend {b}", None)
        until("P2 shows the same column", 6, same_column)
        self.soft("shots", lambda: self.shots("column-pumpkin"))
        say(f"      column rule off: {self.call('P1', 'column', on=0)}")

        self.step(7)
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), f"no sync mismatch ({m.get('mismatchesSent')}, {m.get('failedCreates')})")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--level", type=int, default=24)
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--early", action="store_true", help="host and join before the menus are up")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "specials-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            say(f"output folder: {out_dir}")
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Specials(out_dir).run(args.level, args.min_free_gb, args.early)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SPECIALS RUN PASSED" if finished and clean else "SPECIALS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
