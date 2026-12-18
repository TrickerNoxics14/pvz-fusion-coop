"""Glove after a refused move (2026-12-11, freeze hunt): level 1-2 (Adventure), the host plants a Peashooter, the friend plants
its own, then the friend's glove moves its plant ONTO the host's Peashooter (refused: Occupied), twice; then both leave the
level and the friend enters level 1-3. The friend's copy must stay alive all through (no freeze, no lost lobby).

  py -I tools/bot/scenarios/glove_refused_2p.py [--allow-others]
"""
import argparse, os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE)); sys.path.insert(0, HERE)
import trial_2p  # noqa: E402

base = trial_2p.base
say, check, until = base.say, base.check, base.until
PEASHOOTER = 0
WALLNUT = 3


class Refused(trial_2p.Trial):
    def one(self, n):
        self.call("P1", "enter-level", type=0, number=n, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        time.sleep(1.5)
        for c, wanted in (("P1", (1, 3)), ("P2", (0, 5))):
            for t in wanted:
                try:
                    self.call(c, "pick", plant=t, extra=False)
                except Exception as e:  # noqa: BLE001
                    say(f"      {c} pick {t}: {str(e)[:80]}")
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        until("P2 mirrors", 60, lambda: (None if (lambda v: v.get("gameStatus") == "InGame" and (v.get("mirror") or {}).get("friendOn"))(self.level("P2")) else "not yet", None))
        self.call("P1", "set-sun", sun=9999)
        # Roof level (Adventure 37-45): a plant needs a Flower Pot. Columns 0-2 hold pots; column 6 is a bare roof tile.
        time.sleep(0.5)
        cards = [k for k in self.call("P2", "bank").get("cards") or [] if k]
        if not cards:
            raise base.Failure("the friend has no card")
        k = cards[0]
        self.click("P2", k["x"], k["y"], wait=0.6)
        self.click("P2", base_play.COL_X(1), base_play.ROW_Y(0), wait=1.0)
        mine = [q for q in self.play("P2").get("plants") or [] if q]
        check(bool(mine), "the friend planted its own plant")
        mine_now = [q for q in self.play("P2").get("plants") or [] if q and q["row"] == 0 and q["col"] == 1]
        for _ in range(4):   # onto a bare roof tile (no pot): the game refuses it each time
            if not mine_now:
                break
            q = mine_now[0]
            n0 = self.reply_count()
            self.call("P2", "play-move", id=q["id"], row=2, col=6)   # a bare roof tile
            until("the glove reply", 10, lambda: (None if self.reply_count() > n0 else "none", None))
        p = self.play("P2")
        say(f"      replies {p.get('replies')}, lastText {p.get('lastText')}")
        time.sleep(2.0)
        self.leave_level()   # the host leaves: the friend must come back to the lobby (the freeze showed here)
        self.call("P1", "enter-level", type=0, number=n + 1, timeout_s=60)
        self.wait_level("P2 on the card screen again", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        time.sleep(1.5)
        for c, wanted in (("P1", (1, 3)), ("P2", (0, 5))):
            for t in wanted:
                try:
                    self.call(c, "pick", plant=t, extra=False)
                except Exception:  # noqa: BLE001
                    pass
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready again", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        until("P2 alive and mirrors level 2", 60, lambda: (None if (lambda v: v.get("gameStatus") == "InGame" and (v.get("mirror") or {}).get("friendOn"))(self.level("P2")) else "not yet", None))
        row = {"n": n, "replies": p.get("replies")}
        return row


base_play = trial_2p.play


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--level", type=int, default=41)
    a = ap.parse_args(argv)
    trial_2p.Trial = Refused
    trial_2p.LEVEL_TYPE[0] = 0
    return trial_2p.main(["--only", str(a.level), "--type", "0", "--real"] + (["--allow-others"] if a.allow_others else []))


if __name__ == "__main__":
    sys.exit(main())
