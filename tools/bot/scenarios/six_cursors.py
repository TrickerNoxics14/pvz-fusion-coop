"""Six players on the seed chooser and their co-op cursors in the level (owner 2026-12-09: "show me how the cursor works
in 6-player"). P1 (host) and P2 are real copies; Carol, Dave, Erin and Finn are scripted (fakepeer.LevelBot) and send
cursors as a real friend's game does. Screenshots of both copies: the card screen (each library tab, the 二创植物 tab's
pages), then the level with all six pointing at lawn cells, some holding a plant or the shovel, and moving to other cells.

  py -I tools/bot/scenarios/six_cursors.py [--allow-others] [--min-free-gb N]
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
import fakepeer  # noqa: E402
import four_players as four  # noqa: E402

play, mir, lvl, base = four.play, four.mir, four.lvl, four.base
COPIES = four.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
SCRIPTED = [("Carol", 3), ("Dave", 6), ("Erin", 4), ("Finn", 5)]
# Where each one points, (row, col), and what it holds: first spot, then a move to the second.
SPOTS = {
    "P1": [(0, 2), (1, 5)],
    "P2": [(4, 6), (3, 3)],
    "Carol": [(1, 1), (0, 6)],
    "Dave": [(2, 4), (2, 7)],
    "Erin": [(3, 0), (4, 2)],
    "Finn": [(2, 8), (1, 8)],
}
HOLDS = {"Carol": (fakepeer.CURSOR_PLANT, 3), "Dave": (fakepeer.CURSOR_SHOVEL, 0), "Erin": (fakepeer.CURSOR_NONE, 0), "Finn": (fakepeer.CURSOR_PLANT, 5)}


class SixCursors(four.Four):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def box(self, row, col):
        b = self.call("P1", "box-world", row=row, col=col)
        return b["x"], b["y"]

    def run(self, min_free_gb, allow_others):
        self.bots_extra = []
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.build_hash = self.bots["P1"].status().get("buildHash")

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        friends = []
        for name, plant in SCRIPTED:
            time.sleep(0.5)
            friends.append(self.bot(name, [plant]))
        until("six players", 12, lambda: (lambda st: (None if len(st) == 6 else str(st), st))(mir.util.players_of(self.bots["P1"].status()) or []))
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=1, extra=False)
        self.call("P2", "pick", plant=0, extra=False)
        until("the scripted four are in the level", 12, lambda: (None if all(f.level_seq for f in friends) else "waiting", None))
        time.sleep(1.6)
        self.soft("shot", lambda: self.shots("chooser-basic"))
        for c in COPIES:
            self.soft("custom tab", lambda c=c: self.call(c, "library-tab", tab="custom"))
        time.sleep(1.0)
        for c in COPIES:
            got = self.call(c, "chooser")
            cont = next((k for k in got.get("containers") or [] if k.get("name") == "CustomCards"), None)
            on = [p["index"] + 1 for p in (cont or {}).get("pages") or [] if p.get("active")]
            check(cont is None or len(on) == 1, f"{c}: the 二创植物 tab shows one page ({on})")
        self.soft("shot", lambda: self.shots("chooser-custom-page1"))
        for c in COPIES:
            self.soft("next", lambda c=c: self.call(c, "library-tab", page="next"))
        time.sleep(1.0)
        self.soft("shot", lambda: self.shots("chooser-custom-page2"))
        for c in COPIES:
            self.soft("basic tab", lambda c=c: self.call(c, "library-tab", tab="normal"))

        self.step(3)
        self.call("P2", "start")
        self.wait_level("everyone ready", "P1", lambda v: len(v.get("players") or []) == 6 and all(p["ready"] for p in v.get("players") if p["id"] != 0), 12)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda v: v.get("gameStatus") == "InGame", 25)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 25)
        until("the scripted four started", 8, lambda: (None if all(f.started for f in friends) else "waiting", None))
        time.sleep(3.0)   # the zombies have not come yet; the lawn is clear for the cursors

        for spot in (0, 1):
            for f, (name, _) in zip(friends, SCRIPTED):
                x, y = self.box(*SPOTS[name][spot])
                item, ptype = HOLDS[name]
                f.cursor(x, y, item, ptype)
            for c in COPIES:
                x, y = self.box(*SPOTS[c][spot])
                self.call(c, "point", x=x, y=y)

            def all_shown():
                n1 = len(self.call("P1", "cursors").get("cursors") or [])
                n2 = len(self.call("P2", "cursors").get("cursors") or [])
                return (None if n1 == 5 and n2 == 5 else f"P1 shows {n1}, P2 shows {n2}", (n1, n2))
            (n1, n2), _ = until(f"each copy shows the five others' cursors (spot {spot + 1})", 10, all_shown)
            say(f"      P1 shows {n1}, P2 shows {n2}")
            time.sleep(2.5)   # the arrows glide over and settle
            self.soft("shot", lambda spot=spot: self.shots(f"cursors-spot{spot + 1}"))
        for c in COPIES:
            say(f"      {c} cursors: {self.call(c, 'cursors').get('cursors')}")
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), "no sync mismatch")

        self.step(4)
        for f in friends:
            f.cursor(None, None)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    base.STEPS = {1: "launch", 2: "six players on the card screen", 3: "six cursors on the lawn", 4: "leave"}
    out_dir = os.path.join(base.ROOT, "scenario-runs", "six-cursors-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    test = None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            test = SixCursors(out_dir)
            test.run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            if test:
                test.stop_extra()
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SIX CURSORS RUN PASSED" if finished and clean else "SIX CURSORS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
