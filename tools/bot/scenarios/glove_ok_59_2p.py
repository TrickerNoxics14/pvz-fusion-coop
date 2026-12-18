"""Level 59 (challenge), the friend's glove move that SUCCEEDS (2026-12-11): the friend plants a Peashooter in a Flower Pot
(column 1, row 0), then moves it to another Flower Pot (column 2, row 2): both placeable (the diagnosis). Then both leave and
the friend enters challenge 60. If the friend's copy freezes in the lobby, the refusal is not needed for it.

  py -I tools/bot/scenarios/glove_ok_59_2p.py [--allow-others]
"""
import argparse, os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE)); sys.path.insert(0, HERE)
import trial_2p  # noqa: E402

base = trial_2p.base
say, check, until = base.say, base.check, base.until
base_play = trial_2p.play
PEASHOOTER = 0


class GloveOk(trial_2p.Trial):
    def enter(self, n, type_):
        self.call("P1", "enter-level", type=type_, number=n, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        time.sleep(1.5)
        for c, wanted in (("P1", (1, 3)), ("P2", (0, 5))):
            for t in wanted:
                try: self.call(c, "pick", plant=t, extra=False)
                except Exception: pass
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)

    def one(self, n):
        self.enter(n, 1)
        time.sleep(2.0)
        self.call("P1", "set-sun", sun=9999)
        cards = [k for k in self.call("P2", "bank").get("cards") or [] if k]
        k = cards[0]
        self.click("P2", k["x"], k["y"], wait=0.6)
        self.click("P2", base_play.COL_X(1), base_play.ROW_Y(0), wait=1.0)
        mine = [q for q in self.play("P2").get("plants") or [] if q and q["row"] == 0 and q["col"] == 1]
        check(bool(mine), f"the friend planted in a Flower Pot ({[q.get('type') for q in mine]})")
        if mine:
            n0 = self.reply_count()
            self.call("P2", "play-move", id=mine[0]["id"], row=2, col=2)   # to another Flower Pot: placeable
            until("the glove reply", 10, lambda: (None if self.reply_count() > n0 else "none", None))
            moved = [q for q in self.play("P2").get("plants") or [] if q and q["row"] == 2 and q["col"] == 2]
            check(bool(moved), f"the friend's glove moved it into the Flower Pot at 2,2 ({self.play('P2').get('replies')})")
        time.sleep(2.0)
        self.leave_level()
        self.enter(n + 1, 1)   # challenge 60 next: the friend must come back and enter it
        row = {"n": n, "replies": self.play("P2").get("replies")}
        return row


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    a = ap.parse_args(argv)
    trial_2p.Trial = GloveOk
    return trial_2p.main(["--only", "59", "--real"] + (["--allow-others"] if a.allow_others else []))


if __name__ == "__main__":
    sys.exit(main())
