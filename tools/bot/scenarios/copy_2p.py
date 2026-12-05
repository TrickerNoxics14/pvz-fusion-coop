"""The expensive copy by real clicks: the host takes the normal plant, the friend clicks the same library slot and must
get the copy; and the other way round.

  py -I tools/bot/scenarios/copy_2p.py [--allow-others]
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
SUNFLOWER, PEASHOOTER = 1, 0


class Copy(play.Play):
    def slot(self, c, plant):
        cards = self.call(c, "library", plant=plant)["cards"]
        say(f"      {c} library cards of {plant}: {cards}")
        return cards

    def bank_of(self, c):
        return [(k["type"], bool(k["extra"])) for k in self.call(c, "bank").get("cards") or [] if k]

    def click_slot(self, c, plant):
        """Clicks where the plant's normal card stands in the library (both cards share the spot)."""
        say(f"      {c} clicks the slot of {plant}: {self.call(c, 'library-click', plant=plant)}")
        time.sleep(1.5)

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
        self.call("P1", "enter-level", type=0, number=5, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        time.sleep(2.0)
        self.shots("before")
        # Taken and given back before anyone takes the copy: the friend's library goes back to the normal card.
        self.click_slot("P1", SUNFLOWER)
        top = lambda: self.call("P2", "library-peek", plant=SUNFLOWER)["extra"]
        until("the copy shows for the friend", 5, lambda: (None if top() else "normal on top", None))
        self.call("P1", "unpick", plant=SUNFLOWER, extra=False)
        time.sleep(2.0)
        self.slot("P1", SUNFLOWER); say(f"      P1 bank after returning: {self.bank_of('P1')}")
        until("the normal card is back for the friend", 5, lambda: (None if not top() else "still the copy", None))
        results = {}
        for label, first, second, plant in (("host first", "P1", "P2", SUNFLOWER), ("friend first", "P2", "P1", PEASHOOTER)):
            self.click_slot(first, plant)
            check((plant, False) in self.bank_of(first), f"{label}: {first} took the normal card ({self.bank_of(first)})")
            time.sleep(1.5)
            self.shots(f"{label.replace(' ', '-')}-taken")
            self.slot(second, plant)
            self.click_slot(second, plant)
            results[label] = self.bank_of(second)
            say(f"      {label}: {second} bank now {results[label]}")
            self.shots(f"{label.replace(' ', '-')}-second")
        check((SUNFLOWER, True) in results["host first"], f"the friend gets the copy of the host's plant ({results['host first']})")
        check((PEASHOOTER, True) in results["friend first"], f"the host gets the copy of the friend's plant ({results['friend first']})")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "copy-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Copy(out_dir).go(args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("COPY RUN PASSED" if finished and clean else "COPY RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
