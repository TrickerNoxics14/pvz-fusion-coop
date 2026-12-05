"""Two copies: a seed packet dropped mid-level (friend sees, takes and plants it), the shared conveyor belt, and the
friend's win animation.

  py -I tools/bot/scenarios/fixes_2p.py --allow-others
"""
import argparse, datetime, os, signal, sys, time, traceback
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import challenge_2p as clg  # noqa: E402

play, mir, lvl, base = clg.play, clg.mir, clg.lvl, clg.base
COPIES = clg.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure


class Fixes(clg.Challenges):
    def drops(self, c):
        return self.call(c, "lawn").get("drops") or []

    def belt(self, c):
        return [(x["id"], x["plantType"]) for x in self.call(c, "belt").get("cards") or [] if x]

    def plants(self, c):
        return sorted((p["type"], p["row"], p["col"]) for p in self.play(c).get("plants") or [])

    def friend_plants_with(self, x, y, label):
        """P2 clicks a card at (x, y), then spots on the lawn, until the host's lawn gains a plant."""
        before = len(self.plants("P1"))
        for col in (3, 4, 2, 5, 1):
            for row in (1, 2, 0, 3):
                self.click("P2", x(), y(), wait=0.5)
                self.click("P2", play.COL_X(col), play.ROW_Y(row), wait=0.9)
                if len(self.plants("P1")) > before:
                    return True
        return False

    def start_level(self, n):
        self.call("P1", "enter-level", type=0, number=n, timeout_s=60)

    def go_all(self, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")

        # 1. A packet dropped in an ordinary level.
        self.start_level(5)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=1, extra=False)
        self.call("P2", "pick", plant=0, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees Bob ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        time.sleep(3)
        self.call("P1", "drop-card", type=3, x=play.COL_X(3), y=play.ROW_Y(2))
        until("the friend sees the dropped packet", 10, lambda: (None if self.drops("P2") else "none", None))
        time.sleep(1.0)
        say(f"      drops host {[(d['plantType'], d['x']) for d in self.drops('P1')]} friend {[(d['plantType'], d['x']) for d in self.drops('P2')]}")
        self.shots("drop")
        d = self.drops("P2")[0]
        ok = self.friend_plants_with(lambda: (self.drops("P2") or [d])[0]["x"], lambda: (self.drops("P2") or [d])[0]["y"], "packet")
        self.shots("drop-planted")
        check(ok and any(p[0] == 3 for p in self.plants("P1")), f"the friend planted the dropped packet ({self.plants('P1')})")
        check(not self.drops("P1"), f"it is gone from the host's lawn ({self.drops('P1')})")
        # 2. The trophy.
        self.call("P1", "timescale", value=6.0)
        end = time.time() + 300
        while not self.call("P1", "lawn").get("prizes") and time.time() < end:
            self.soft("kill", lambda: self.call("P1", "kill-zombies"))
            time.sleep(1.0)
        self.call("P1", "timescale", value=1.0)
        time.sleep(3)
        prize = self.call("P1", "lawn")["prizes"][0]
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        time.sleep(2.2)
        self.shots("win-animation")
        say(f"      prizes host {self.call('P1', 'lawn').get('prizes')} friend {self.call('P2', 'lawn').get('prizes')}")
        time.sleep(12)
        self.shots("after-win")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        time.sleep(8)

        # 3. The conveyor belt: the same cards for both.
        self.start_level(27)
        self.wait_level("P2 mirrors the belt level", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 90)
        until("cards on both belts", 40, lambda: (None if len(self.belt("P1")) >= 3 and len(self.belt("P2")) >= 3 else f"{self.belt('P1')} {self.belt('P2')}", None))
        def same():
            h, f = self.belt("P1"), self.belt("P2")
            return (None if [t for _, t in h][:len(f)] == [t for _, t in f] and abs(len(h) - len(f)) <= 1 else f"{h} / {f}", None)
        until("both belts show the same cards", 15, same)
        say(f"      belt host {self.belt('P1')}\n      belt friend {self.belt('P2')}")
        self.shots("belt")
        count = len(self.belt("P1"))
        def card(key):
            cards = [k for k in self.call("P2", "belt").get("cards") or [] if k]
            return cards[0][key]
        time.sleep(6)
        first = self.belt("P2")[0]
        check(self.friend_plants_with(lambda: card("x"), lambda: card("y"), "belt"), f"the friend planted from the belt ({self.plants('P1')})")
        time.sleep(2)
        check(first[1] not in [p[1] for p in []] and first[0] not in [i for i, _ in self.belt("P2")], f"that card left the friend's belt ({first})")
        until("both belts agree again", 15, same)
        say(f"      after: belt host {len(self.belt('P1'))} (was {count}), friend {len(self.belt('P2'))}")
        self.shots("belt-after")
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")
        self.assert_isolated(COPIES)


def main():
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args()
    out = os.path.join(base.ROOT, "scenario-runs", "fixes-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, before = False, False, None
    kept = {c: os.path.join(out, "kept-save-" + c) for c in COPIES}
    import shutil
    for c in COPIES:
        shutil.copytree(clg.save_dir(c), kept[c])
    with open(os.path.join(out, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Fixes(out).go_all(args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(before, out)
            for c in COPIES:
                shutil.rmtree(clg.save_dir(c), ignore_errors=True)
                shutil.copytree(kept[c], clg.save_dir(c))
        say("FIXES RUN PASSED" if finished and clean else "FIXES RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
