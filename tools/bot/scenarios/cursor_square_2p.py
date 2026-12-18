"""The co-op cursor option: P1 has "Legacy cursors" off, P2 keeps it on (the default). Level 2 together.
  P1 sees Bob as Replanted's co-op cursor (corner box, arrow, shadow) on the lawn cell he points at, holding a card
  or not, and as the dot off the lawn; P2 (legacy) never sees the box, only the dot as always.

  py -I tools/bot/scenarios/cursor_square_2p.py [--allow-others] [--min-free-gb N]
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
import cursor_2p as c2  # noqa: E402

play, base, lvl, mir = c2.play, c2.base, c2.lvl, c2.mir
say, check, until, Failure = c2.say, c2.check, c2.until, c2.Failure
COPIES = c2.COPIES
SUNFLOWER, PEASHOOTER = c2.SUNFLOWER, c2.PEASHOOTER


class Square(c2.Cursor):
    def seen(self, c, who):
        got = self.call(c, "cursors").get("cursors") or []
        return next((k for k in got if k["name"] == who), None)

    def run(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "lobby-set", legacyCursors=0)   # P1: the square; P2: legacy
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=SUNFLOWER, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)
        self.call("P1", "timescale", value=1.0)

        self.step(3)
        self.call("P2", "point", x=2.0, y=-1.0)
        v, _ = until("P1 sees Bob's box on the lawn with an empty hand", 8, lambda: ((lambda h: None if h and h["square"] and h["item"] == "None" else str(h))(self.seen("P1", "Bob")), None))
        self.soft("shot", lambda: self.shots("box-empty-hand"))

        self.step(4)
        self.call("P1", "set-sun", sun=1000)
        k = self.card("P2", PEASHOOTER)
        until("P2 card ready", 40, lambda: (None if (lambda c: c["cd"] >= c["fullCd"])(self.card("P2", PEASHOOTER)) else "cooling", None))
        self.click("P2", k["x"], k["y"], wait=0.8)
        px, py = 0.5, 0.0
        self.call("P2", "point", x=px, y=py)
        hit = [None]

        def square():
            h = self.seen("P1", "Bob")
            hit[0] = h
            ok = h and h["square"] and h["item"] == "Plant" and abs(h["cellX"] - px) < 1.2 and abs(h["cellY"] - py) < 1.2
            return (None if ok else str(h), h)
        until("P1 sees Bob's card as a square on the cell under (0.5, 0.0)", 8, square)
        say(f"      the square: {hit[0]}")
        check(hit[0]["cellX"] != px or hit[0]["cellY"] != py, "the square is on the cell centre, not on the pointer")
        self.soft("shot", lambda: self.shots("square-held-card"))
        # Replanted's movement: the box snaps to the new lane's cell, the arrow glides after the pointer, then settles
        # back over the box within 2 s (GamepadCursorController: m_cursorResetTime).
        time.sleep(2.5)
        h0 = self.seen("P1", "Bob")
        up = h0["arrowY"] - h0["cellY"]
        check(0.6 < up < 1.2, f"at rest the arrow is over the box (arrow {h0['arrowY']}, cell {h0['cellY']})")
        self.call("P2", "point", x=px, y=py - 1.67)   # one lane down
        trail = []
        for _ in range(10):
            h = self.seen("P1", "Bob")
            trail.append((h["cellY"], h["arrowY"], h["arrowTimer"]))
            time.sleep(0.05)
        say(f"      lane change (cellY, arrowY, timer): {trail}")
        new_cell = trail[-1][0]
        check(new_cell < h0["cellY"] - 1.0, "the box moved down a lane")
        between = [a for (cy, a, t) in trail if new_cell + up + 0.05 < a < h0["arrowY"] - 0.05]
        check(len(between) >= 2, f"the arrow passed through in-between places, not one jump ({len(between)} frames between)")
        time.sleep(2.5)
        h1 = self.seen("P1", "Bob")
        check(abs(h1["arrowY"] - (h1["cellY"] + up)) < 0.02 and h1["arrowTimer"] >= 2.0, f"settled over the new box: {h1}")
        self.call("P2", "point", x=px, y=py)
        time.sleep(0.5)   # half the arrow's 1 s loop later: the arrow at the other end of its bob
        self.soft("shot", lambda: self.shots("square-held-card-later"))
        # P2 keeps the legacy dot for Alice.
        k1 = self.card("P1", SUNFLOWER)
        self.click("P1", k1["x"], k1["y"], wait=0.8)
        self.call("P1", "point", x=-2.0, y=-2.0)
        until("P2 (legacy) sees Alice's card with no square", 8, lambda: ((lambda h: None if h and h["item"] == "Plant" and not h["square"] else str(h))(self.seen("P2", "Alice")), None))
        # Pointer off the lawn while holding: back to the dot.
        self.call("P2", "point", x=0.5, y=4.6)   # on the screen, above the top row (rows are 1.67 high; row 0 is centred at 2.87)
        until("P1: off the lawn the dot is used", 8, lambda: ((lambda h: None if h and not h["square"] else str(h))(self.seen("P1", "Bob")), None))
        self.soft("shot", lambda: self.shots("legacy-and-square"))
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), "no sync mismatch and nothing failed to build")
        self.step(5)
        self.call("P2", "leave")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "square-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Square(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SQUARE RUN PASSED" if finished and clean else "SQUARE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
