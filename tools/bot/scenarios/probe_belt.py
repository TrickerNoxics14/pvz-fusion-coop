"""Conveyor design probe: one copy, no session, on levels 27, 36 and 45. Lists the belt as it fills, makes cards, hands
one a chosen plant, and uses one with injected clicks.

  py -I tools/bot/scenarios/probe_belt.py [--allow-others]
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
import play_level as pl  # noqa: E402

base, COPIES = pl.base, pl.COPIES
say, Failure = base.say, base.Failure


class Belt(pl.Level):
    def belt(self, **kw):
        return self.call("P1", "belt", **kw)

    def cards(self, b=None):
        return [(c["type"], c["plantType"], c["cost"], c["x"], c["y"]) for c in (b or self.belt()).get("cards") or [] if c]

    def shot(self, name):
        self.soft("shot", lambda: self.call("P1", "screenshot", path=os.path.join(self.out, name + ".png")))

    def level_probe(self, n):
        say(); say(f"=== level {n}")
        self.call("P1", "enter-level", type=0, number=n, timeout_s=60)
        self.wait_level("level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 30)
        say(f"INFO {n} {self.call('P1', 'level-info')}")
        # A card handed another plant while the belt is still short, so its picture is on screen.
        self.belt(make=1, type=1179)
        time.sleep(3.0)
        say(f"HANDED {n} {self.cards()}")
        say(f"BANK {n} {[(c['type'], c.get('plantType')) for c in self.call('P1', 'bank').get('cards') or [] if c]}")
        self.shot(f"belt-{n}-handed")
        for i in range(3):
            time.sleep(4)
            b = self.belt()
            say(f"BELT {n} t{i}: n={len(b.get('cards') or [])} count={b.get('count')} interval={b.get('interval')} speed={b.get('speed')} clear={b.get('clearButton')}")
            say(f"CARDS {n} {b.get('cards')}")
        say(f"POOL {n} {b.get('pool')}")
        say(f"SHARED {n} {b.get('shared')}")
        self.shot(f"belt-{n}")
        b = self.belt(make=1, type=1179)
        time.sleep(1.0)
        say(f"MADE {n} {b.get('made')} -> {self.cards()[-2:]}")
        self.shot(f"belt-{n}-made")
        for _ in range(20):
            self.belt(make=1)
        time.sleep(1.5)
        say(f"FULL {n}: forced 20 more -> {len(self.cards())} cards (a forced call skips the game's limit of 13)")
        time.sleep(6)
        say(f"FULL {n}: 6 s later {len(self.cards())} cards")
        # Use the first card with real clicks.
        first = self.belt()["cards"][0]
        before = len(self.cards())
        plants0 = len(self.call("P1", "play").get("plants") or [])
        self.call("P1", "fake-click", x=first["x"], y=first["y"]); time.sleep(0.8)
        say(f"HELD {n} {self.call('P1', 'bank').get('mouse')}")
        self.call("P1", "fake-click", x=play.COL_X(2), y=play.ROW_Y(2)); time.sleep(0.8)
        after = self.call("P1", "play").get("plants") or []
        say(f"USED {n}: card {first['type']}/{first['plantType']} cards {before}->{len(self.cards())}, plants {plants0}->{len(after)} {[p['type'] for p in after]}")
        self.shot(f"belt-{n}-used")
        self.call("P1", "to-menu")
        time.sleep(4)

    levels = (27, 36, 45)

    def run(self, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        for n in self.levels:
            self.soft(f"level {n}", lambda n=n: self.level_probe(n))
        self.assert_isolated(["P1"])


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--level", type=int)
    args = ap.parse_args(argv)
    if args.level:
        Belt.levels = (args.level,)
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "belt-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            logs_before = pl.mir.util.snapshot_logs(base.ROOT, COPIES)
            Belt(out_dir).run(args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("BELT PROBE FINISHED" if finished and clean else "BELT PROBE STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
