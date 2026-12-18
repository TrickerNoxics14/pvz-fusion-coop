"""Stage 3e: joining a running level. P1 starts level 2 alone; P2 joins mid-level (new), plays; leaves and rejoins with its
cards; leaves again and the host continues without it. Screenshots at each step.

  py -I tools/bot/scenarios/late_2p.py [--allow-others] [--min-free-gb N]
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
COL_X, ROW_Y = play.COL_X, play.ROW_Y
base.STEPS = {1: "launch", 2: "P1 starts alone", 3: "P2 joins mid-level", 4: "P2 leaves and rejoins", 5: "continue without", 6: "leave"}


class Late(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def waiting(self):
        return self.call("P1", "waiting")

    def join_late(self, label, picks):
        self.join("P2")
        until("P1 waits and pauses", 15, lambda: (lambda w: (None if w["for"] and w["timeScale"] == 0 else str(w), w))(self.waiting()))
        self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 90)
        self.soft("shot", lambda: self.shots(label + "-picking"))
        for t in picks:
            say(f"      P2 pick {t}: {self.soft('pick', lambda t=t: self.call('P2', 'pick', plant=t, extra=False))}")
        cards = [k["type"] for k in self.call("P2", "bank").get("cards") or [] if k]
        say(f"      P2 bank before start: {cards}")
        self.call("P2", "start")
        self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 40)
        until("P1 runs again", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))
        until("same plants on both", 10, lambda: (None if self.plants("P1") == self.plants("P2") else f"P1 {self.plants('P1')} P2 {self.plants('P2')}", None))
        self.soft("shot", lambda: self.shots(label + "-in"))
        return cards

    def plants(self, c):
        return sorted((p["type"], p["row"], p["col"]) for p in self.call(c, "play").get("plants") or [])

    def plant_by_click(self, t, row, col):
        until("P2 card ready", 40, lambda: (None if (lambda k: k["cd"] >= k["fullCd"])(self.card("P2", t)) else "cooling", None))
        self.request(t, row, col, "Ok")

    def late(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P1 on the card screen", "P1", lambda lv: lv.get("onCardScreen"), 60)
        self.call("P1", "pick", plant=1, extra=False)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 25)
        self.call("P1", "set-sun", sun=3000)
        for r in range(5):
            self.call("P1", "plant", type=0, row=r, col=0)

        self.step(3)
        self.join_late("new", [0, 3])
        self.plant_by_click(0, 2, 2)
        check(any(p["row"] == 2 and p["col"] == 2 and p["owner"] != 0 for p in self.call("P1", "play")["plants"]), "the latecomer's plant is on P1, owned by it")

        self.step(4)
        # The connection dies with no goodbye (a crash or a lost line): the host waits for the friend. A friend who presses Leave
        # on purpose no longer holds the host (co-op menus goal 11), so the drop is made with drop-link.
        self.call("P2", "drop-link")
        until("P1 waits and pauses", 40, lambda: (lambda w: (None if w["for"] == ["Bob"] and w["timeScale"] == 0 else str(w), w))(self.waiting()))
        self.soft("shot", lambda: self.shots("waiting"))
        cards = self.join_late("rejoin", [])
        check(sorted(cards) == [0, 3], f"P2 got its cards back without picking ({cards})")
        self.plant_by_click(0, 3, 2)

        self.step(5)
        self.call("P2", "drop-link")   # a lost connection (a deliberate Leave no longer holds the host)
        until("P1 waits again", 40, lambda: (None if self.waiting()["for"] else "not waiting", None))
        self.call("P1", "continue-without")
        until("P1 runs again", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))
        self.soft("shot", lambda: self.shots("continued"))

        self.step(6)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "late2p-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Late(out_dir).late(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("LATE RUN PASSED" if finished and clean else "LATE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
