"""Chinese Chess together: both see the same pieces; the friend makes moves (the host's game judges them).

  py -I tools/bot/scenarios/chess_2p.py [--allow-others]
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
import challenge_2p as clg  # noqa: E402

play, mir, lvl, base = clg.play, clg.mir, clg.lvl, clg.base
COPIES = clg.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
LEVEL = 131


class Chess(clg.Challenges):
    def pieces(self, c):
        return sorted((p["type"], p["row"], p["col"], p["id"]) for p in self.play(c).get("plants") or [])

    def places(self, c):
        return sorted((t, r, col) for t, r, col, _ in self.pieces(c))

    def one_move(self, label):
        """Asks the host for moves until one of the pieces accepts one (the rules differ per piece)."""
        before = self.places("P1")
        for t, row, col, ident in self.pieces("P2"):
            for dr, dc in ((0, 1), (-1, 0), (1, 0), (0, 2), (-1, 2), (1, 2), (0, -1), (2, 0), (-2, 0), (1, 1)):
                r2, c2 = row + dr, col + dc
                if not (0 <= r2 < 7 and 0 <= c2 < 10):
                    continue
                n0, ok = self.reply_count(), (self.play("P2").get("replies") or {}).get("Ok", 0)
                if not self.call("P2", "play-move", id=ident, row=r2, col=c2).get("sent"):
                    time.sleep(0.5)
                    continue
                until("a reply", 8, lambda: (None if self.reply_count() > n0 else "none", None))
                if (self.play("P2").get("replies") or {}).get("Ok", 0) > ok:
                    say(f"      {label}: piece {t} moved {row},{col} -> {r2},{c2}")
                    time.sleep(2.0)
                    check(self.places("P1") != before, "the host's board changed")
                    return
        raise Failure(f"{label}: no move was accepted (replies {self.play('P2').get('replies')}, pieces {self.pieces('P1')})")

    def go(self, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=1, number=LEVEL, timeout_s=60)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        time.sleep(4)
        say(f"      pieces {self.pieces('P1')}")
        say(f"      bank {[(k['type'], k['cost']) for k in self.call('P1', 'bank')['cards'] if k]}")
        check(self.places("P1") == self.places("P2") and self.places("P1"), "the same pieces on both")
        self.shots("start")
        for i in range(1, 4):
            self.one_move(f"move {i}")
            until("both boards agree", 8, lambda: (None if self.places("P1") == self.places("P2") else f"{self.places('P1')} / {self.places('P2')}", None))
            self.shots(f"move{i}")
            time.sleep(6)   # the zombies' turn
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")
        self.shots("counter")
        # A friend buys a piece with one of the level's cards.
        self.call("P1", "set-sun", sun=3000)
        time.sleep(1.0)
        card = [k for k in self.call("P2", "bank")["cards"] if k][0]
        n0, count = self.reply_count(), len(self.places("P1"))
        self.click("P2", card["x"], card["y"], wait=0.6)
        self.click("P2", play.COL_X(0), play.ROW_Y(0), wait=1.0)
        time.sleep(2)
        say(f"      after buying: replies {self.play('P2').get('replies')}, pieces {len(self.places('P1'))} (was {count}) / {len(self.places('P2'))}")
        self.shots("bought")
        # Play on to the trophy: clear the zombies after each move so the waves run out.
        for turn in range(1, 45):
            if self.call("P1", "lawn").get("prizes") or self.level("P1").get("gameStatus") != "InGame":
                break
            self.call("P1", "timescale", value=4.0)
            try:
                self.one_move(f"turn {turn}")
            except Exception as e:  # noqa: BLE001
                say(f"      turn {turn}: {str(e)[:150]}")
            for _ in range(5):
                self.soft("kill", lambda: self.call("P1", "kill-zombies"))
                time.sleep(0.8)
        say(f"      end: status {self.level('P1').get('gameStatus')}, trophy {bool(self.call('P1', 'lawn').get('prizes'))}, pieces {len(self.places('P1'))}/{len(self.places('P2'))}")
        self.shots("end")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "chess-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Chess(out_dir).go(args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("CHESS RUN PASSED" if finished and clean else "CHESS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
