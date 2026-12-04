"""Puzzle together: levels 2 to 10 are loaded by a host and a friend; lawns, cards and brains must agree and the friend's
zombies must arrive in the column it chose. One level is also played by the friend's own clicks and then won, and both
test saves are compared.

  py -I tools/bot/scenarios/puzzle_2p.py [--only 2,3] [--win 2] [--allow-others]
"""
import argparse
import datetime
import json
import os
import shutil
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import challenge_2p as clg  # noqa: E402
import probe_win  # noqa: E402

play, mir, lvl, base = clg.play, clg.mir, clg.lvl, clg.base
COPIES = clg.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure


class Puzzles(clg.Challenges):
    def zombies(self, c):
        return [z for z in self.call(c, "lawn").get("zombies") or [] if z.get("status") != "Dying" and (z.get("health") or 0) > 0]

    def cards(self, c):
        return [k for k in self.call(c, "bank").get("cards") or [] if k]

    def brains(self, c):
        return self.call(c, "lawn").get("brains")

    def enter_puzzle(self, n):
        self.call("P1", "enter-level", type=2, number=n, timeout_s=60)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        until("P2 has zombie cards", 10, lambda: (None if self.cards("P2") else "none", None))
        time.sleep(1.5)

    def ready(self, zombie):
        until(f"card {zombie} ready", 30, lambda: (None if (lambda k: k["cd"] >= k["fullCd"])(next(q for q in self.cards("P2") if q["zombie"] == zombie)) else "cooling", None))

    def one(self, n):
        row = {"n": n}
        self.enter_puzzle(n)
        c1, c2 = [(k["zombie"], k["cost"]) for k in self.cards("P1")], [(k["zombie"], k["cost"]) for k in self.cards("P2")]
        row["cards"] = c2
        check(c1 == c2 and c2, f"the same zombie cards on both ({c1} / {c2})")
        row["lawn"] = self.same("at the start")
        row["brains"] = [self.brains(c) for c in COPIES]
        check(row["brains"][0] == row["brains"][1], f"the same brains ({row['brains']})")
        self.shots(f"{n}-start")
        self.call("P1", "set-sun", sun=2000)
        time.sleep(0.5)
        card = min(self.cards("P2"), key=lambda k: abs(k["cost"]))
        n0, before = self.reply_count(), len(self.zombies("P1"))
        check(self.call("P2", "play-zombie", type=card["zombie"], row=2, col=7).get("sent") is True, "P2 sent a zombie to row 2 column 7")
        until("the host's reply", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        z, _ = until("the zombie on the host", 6, lambda: (None if len(self.zombies("P1")) > before else "none", self.zombies("P1")))
        row["sent"] = [(q.get("type"), q.get("row"), q.get("x")) for q in z]
        check(any(q.get("row") == 2 and 3.0 < q.get("x", 0) < 6.0 for q in z), f"it stands near column 7 ({row['sent']})")
        time.sleep(4)
        row["later"] = [sorted((q.get("type"), q.get("row")) for q in self.zombies(c)) for c in COPIES]
        row["later_lawn"] = self.same("after sending")
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")
        self.shots(f"{n}-sent")
        return row

    def win(self, n, before):
        self.enter_puzzle(n)
        # The friend's own clicks: its card, then a lawn spot behind the red line.
        self.call("P1", "set-sun", sun=2000)
        time.sleep(0.5)
        card = self.cards("P2")[0]
        self.ready(card["zombie"])
        n0, count = self.reply_count(), len(self.zombies("P1"))
        self.click("P2", card["x"], card["y"], wait=0.6)
        self.click("P2", play.COL_X(6), play.ROW_Y(1), wait=0.5)
        until("the host's reply to the click", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        until("the clicked zombie on the host", 6, lambda: (None if len(self.zombies("P1")) > count else "none", None))
        say(f"      clicked zombie: {[(z.get('row'), z.get('x')) for z in self.zombies('P1')]}")
        self.shots(f"{n}-clicked")
        # Then the host's side clears the plants and walks to the brains.
        for t in (39, 39, 39, 9, 9):
            for r in range(5):
                self.soft("zombie", lambda r=r, t=t: self.call("P1", "mirror-test-spawn", kind="zombie", type=t, row=r))
            time.sleep(0.5)
        self.call("P1", "timescale", value=6.0)
        mid = None
        start = time.monotonic()
        sent = start
        while not self.call("P1", "lawn").get("prizes"):
            if time.monotonic() - sent > 8:   # a squash or a mine can take a runner: send more to the rows still standing
                sent = time.monotonic()
                for r in self.brains("P1") or []:
                    self.soft("zombie", lambda r=r: self.call("P1", "mirror-test-spawn", kind="zombie", type=9, row=r))
            if time.monotonic() - start > 120 or self.level("P1").get("gameStatus") != "InGame":
                raise Failure(f"puzzle {n}: no trophy ({self.level('P1').get('gameStatus')}, brains {self.brains('P1')})")
            b = self.brains("P1")
            if mid is None and b is not None and 0 < len(b) < 5:
                self.call("P1", "timescale", value=0.0)
                time.sleep(1.0)
                mid = [self.brains(c) for c in COPIES]
                check(mid[0] == mid[1], f"eaten brains are gone on both ({mid})")
                self.shots(f"{n}-brains")
                self.call("P1", "timescale", value=6.0)
            time.sleep(0.3)
        self.call("P1", "timescale", value=1.0)
        time.sleep(4)
        prize = self.call("P1", "lawn")["prizes"][0]
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        until("P2's save has the puzzle", 20, lambda: (None if probe_win.read(clg.save_dir("P2"))["playerData.json"]["IZLevelCompleted"][n] else "not yet", None))
        time.sleep(5)
        self.shots(f"{n}-won")
        for c in COPIES:
            out = []
            probe_win.diff(before[c], probe_win.read(clg.save_dir(c)), "", out)
            say(f"      {c} save changes: {[x[:90] for x in out]}")


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--only")
    ap.add_argument("--win", type=int)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    todo = list(range(2, 11)) if args.only is None else [int(x) for x in args.only.split(",") if x]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "puzzle-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    base.STEPS = {1: "launch", 2: "puzzles together"}
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    kept = {c: os.path.join(out_dir, "kept-save-" + c) for c in COPIES}
    for c in COPIES:
        shutil.copytree(clg.save_dir(c), kept[c])
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Puzzles(out_dir).run(todo, args.win, args.allow_others, [])
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
            for c in COPIES:
                for folder, _, files in os.walk(kept[c]):
                    for f in files:
                        src = os.path.join(folder, f)
                        shutil.copy2(src, os.path.join(clg.save_dir(c), os.path.relpath(src, kept[c])))
        say("PUZZLE RUN PASSED" if finished and clean else "PUZZLE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
