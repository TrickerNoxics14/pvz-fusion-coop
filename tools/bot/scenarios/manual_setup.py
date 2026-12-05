"""Sets two test copies up for the owner to click by hand, then leaves them running.
P1 (Alice) hosts, P2 (Bob) is in the level. End with: launch.ps1 -Kill and owner-save.ps1 -Compare.

  py -I tools/bot/scenarios/manual_setup.py glove|iz [--min-free-gb N]
"""
import argparse
import datetime
import os
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
say, Failure = base.say, base.Failure
base.STEPS = {1: "setup"}


class Setup(play.Play):
    def go(self, what, min_free_gb):
        running = self.bots_up()
        if not running:
            cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2", "-AllowOthers") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else [])
            code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
            if code != 0:
                raise Failure(f"launch failed (exit {code})")
            self.setup()
            self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
            self.join("P2")
            self.wait_session("both in", ["P1", "P2"], 15)
        else:
            self.soft("to menu", lambda: self.call("P1", "to-menu"))
            time.sleep(6)
        self.call("P1", "lobby-close")
        if what == "travel":   # Travel Survival with the first round already won: the modifier vote is open
            self.call("P1", "enter-level", type=3, number=8, timeout_s=60)
            self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 90)
            self.call("P1", "pick", plant=1, extra=False)
            self.call("P2", "pick", plant=0, extra=False)
            self.call("P2", "start")
            self.wait_level("P1 sees Bob ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
            self.call("P1", "start")
            self.wait_level("P2 in the level", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
            self.call("P1", "timescale", value=8.0)
            end = time.time() + 240
            while self.level("P1").get("gameStatus") == "InGame" and time.time() < end:
                self.soft("kill", lambda: self.call("P1", "kill-zombies"))
                time.sleep(1.0)
            self.call("P1", "timescale", value=1.0)
            say(f"READY: the modifier cards are up ({self.level('P1').get('gameStatus')}). Vote in both windows.")
            return
        if what == "glove":
            self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
            self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
            self.call("P1", "pick", plant=1, extra=False)
            self.call("P2", "pick", plant=0, extra=False)
            self.call("P2", "start")
            self.wait_level("P1 sees Bob ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
            self.call("P1", "start")
        else:
            self.call("P1", "enter-level", type=1, number=163, timeout_s=60)
        self.wait_level("P2 in the level", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        self.call("P1", "timescale", value=0.4)
        if what == "glove":
            self.call("P1", "set-sun", sun=2000)
            for r in range(5):
                self.call("P1", "plant", type=0, row=r, col=0)
            self.call("P1", "plant", type=3, row=2, col=3)
        say("READY: click in the P2 (Bob) window")

    def bots_up(self):
        try:
            self.bots["P1"].status()
            return True
        except Exception:  # noqa: BLE001
            return False


def main():
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("what", choices=["glove", "iz", "travel"])
    ap.add_argument("--min-free-gb", type=float)
    args = ap.parse_args()
    out = os.path.join(base.ROOT, "scenario-runs", "manual-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    os.makedirs(out, exist_ok=True)
    with open(os.path.join(out, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        say(out)
        s = Setup(out)
        if not s.bots_up():
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out)
            if code != 0:
                say("owner-save snapshot failed; nothing launched")
                return 2
        s.go(args.what, args.min_free_gb)
    return 0


if __name__ == "__main__":
    sys.exit(main())
