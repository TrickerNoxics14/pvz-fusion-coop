"""Blessings and Curses together (challenges 119, 120): the difficulty menu (the game's multiple-choice screen) is voted
on: the friend's own menu goes and its vote box shows; one vote of two keeps the menu; both pick the first: the host's game
takes it and both games run again (the friend's too: 2026-12-10, its game had stayed paused after a vote).

  py -I tools/bot/scenarios/blessings_2p.py [--only 119,120] [--allow-others]
"""
import argparse
import os
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)

import trial_2p  # noqa: E402

base = trial_2p.base
say, check, until = base.say, base.check, base.until


class Blessings(trial_2p.Trial):
    def one(self, n):
        row = {"n": n}
        self.call("P1", "enter-level", type=1, number=n, timeout_s=60)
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
        until("the friend's vote box", 40, lambda: (None if self.call("P2", "find-text", text="Vote for") else "not yet", None))
        time.sleep(1.5)
        self.shots(f"{n}-vote")
        self.call("P2", "vote", option=0)
        time.sleep(1.5)
        check(self.level("P1").get("gameStatus") == "Pause", "one vote of two: the menu stays")
        self.call("P1", "vote", option=0)
        self.wait_level("P1 runs", "P1", lambda v: v.get("gameStatus") == "InGame", 20)
        self.wait_level("P2 runs again", "P2", lambda v: v.get("gameStatus") == "InGame" and (v.get("mirror") or {}).get("friendOn"), 20)
        time.sleep(3.0)
        self.shots(f"{n}-running")
        m = self.level("P2").get("mirror") or {}
        row["sync"] = [m.get("mismatchesSent"), m.get("failedCreates")]
        check(not any(row["sync"]), f"no sync mismatch ({row['sync']})")
        return row


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", default="119,120")
    ap.add_argument("--allow-others", action="store_true")
    a = ap.parse_args(argv)
    trial_2p.Trial = Blessings
    return trial_2p.main(["--only", a.only, "--real"] + (["--allow-others"] if a.allow_others else []))


if __name__ == "__main__":
    sys.exit(main())
