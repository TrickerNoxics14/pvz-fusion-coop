"""Vasebreaker together: every vase level loads for host and friend with the same vases; the friend breaks a vase by
clicking it, takes a dropped card by clicking it and plants it; one level is then cleared and won.

  py -I tools/bot/scenarios/vase_2p.py [--only 102,103] [--win 102] [--allow-others]
"""
import argparse
import datetime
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
LEVELS = [int(x) for x in os.environ.get("VASE_LEVELS", "102,103,115,175,176,177").split(",")]   # 122 has random rules (isSuperRandom, pvpScaryPot): solo


class Vases(clg.Challenges):
    def lawn(self, c):
        return self.call(c, "lawn")

    def pots(self, c):
        return sorted((g["row"], g["col"]) for g in self.lawn(c).get("gridItems") or [] if g.get("class", "").endswith("ScaryPot"))

    def drops(self, c):
        return self.lawn(c).get("drops") or []

    def zombies(self, c):
        return sorted((z.get("type"), z.get("row")) for z in self.lawn(c).get("zombies") or [] if (z.get("health") or 0) > 0)

    def enter_vase(self, n):
        self.call("P1", "enter-level", type=1, number=n, timeout_s=60)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        time.sleep(2.0)

    def pot_xy(self, row, col):
        # Rows of a five-row lawn at night/day; the pot's body stands a little above the row's plant line.
        return float(play.COL_X(col)), float(play.ROW_Y(row))

    def friend_break(self, row, col):
        n0 = self.reply_count()
        x, y = self.pot_xy(row, col)
        self.click("P2", x, y, wait=0.5)
        until(f"reply to P2's click on vase {row},{col}", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        until("the vase is gone on both", 8, lambda: (None if (row, col) not in self.pots("P1") and (row, col) not in self.pots("P2") else f"{(row, col) in self.pots('P1')}/{(row, col) in self.pots('P2')}", None))

    def one(self, n):
        row = {"n": n}
        self.enter_vase(n)
        a, b = self.pots("P1"), self.pots("P2")
        check(a == b and a, f"the same vases on both ({len(a)}/{len(b)})")
        row["vases"] = len(a)
        self.shots(f"{n}-start")
        # Break vases (the host's side) until a card lies there, then compare what both see.
        broken = []
        for r, c in sorted(a, key=lambda p: -p[1]):
            self.call("P1", "break-pot", row=r, col=c)
            broken.append((r, c))
            time.sleep(1.2)
            if self.drops("P1"):
                break
        self.call("P1", "timescale", value=0.0)
        time.sleep(1.5)
        h, f = sorted(d["plantType"] for d in self.drops("P1")), sorted(d["plantType"] for d in self.drops("P2"))
        check(h == f and h, f"the same dropped cards on both ({h}/{f})")
        check(self.pots("P1") == self.pots("P2"), f"the same vases after breaking {broken}")
        row["drops"] = h
        row["zombies"] = [self.zombies(c) for c in COPIES]
        check(row["zombies"][0] == row["zombies"][1], f"the same zombies ({row['zombies']})")
        self.shots(f"{n}-dropped")
        self.call("P1", "timescale", value=1.0)
        sync = [(self.level(c).get("mirror") or {}) for c in COPIES]
        check(not sync[1].get("mismatchesSent") and not sync[0].get("hostMismatches") and not sync[1].get("failedCreates"), f"no sync mismatch ({sync[1].get('mismatchesSent')}/{sync[0].get('hostMismatches')}/{sync[1].get('failedCreates')})")
        return row

    def play_by_clicks(self, n):
        self.enter_vase(n)
        far = sorted(self.pots("P1"), key=lambda p: (-p[1], p[0]))
        for r, c in far:
            self.friend_break(r, c)
            time.sleep(0.8)
            if self.drops("P2"):
                break
        check(bool(self.drops("P2")), "a card lies on P2 after its own clicks")
        self.shots(f"{n}-friend-broke")
        d = self.drops("P2")[0]
        n0 = self.reply_count()
        self.click("P2", d["x"], d["y"], wait=0.8)
        until("the host answers the pick up", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        until("the card is gone on the host", 8, lambda: (None if len([q for q in self.drops("P1")]) < 1 or all(q["plantType"] != d["plantType"] or abs(q["x"] - d["x"]) > 0.2 for q in self.drops("P1")) else "still there", None))
        # A refused planting (the cell is taken) must leave the card with the friend.
        self.call("P1", "plant", type=901, row=2, col=2)   # an ultimate plant takes no fusion
        time.sleep(1.0)
        n0 = self.reply_count()
        self.click("P2", float(play.COL_X(2)), float(play.ROW_Y(2)), wait=0.8)
        until("the host answers the taken cell", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        time.sleep(0.8)
        say(f"      after the refusal: replies {self.play('P2').get('replies')} cards {[(q['plantType'], q['held']) for q in self.drops('P2')]}")
        mine = [q for q in self.drops("P2") if q["plantType"] == d["plantType"] and not q["held"]]
        check(bool(mine), "the refused card is still on P2")
        self.click("P2", mine[-1]["x"], mine[-1]["y"], wait=0.8)   # pick it up again
        n0 = self.reply_count()
        plants = len(self.lawn("P1").get("plants") or [])
        self.click("P2", float(play.COL_X(1)), float(play.ROW_Y(2)), wait=0.8)
        until("the host answers the planting", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        until("the plant is on both", 8, lambda: (None if all(len(self.lawn(c).get("plants") or []) > plants for c in COPIES) else "not yet", None))
        say(f"      replies {self.play('P2').get('replies')}; plants {[(p['type'], p['row'], p['col']) for p in self.lawn('P1').get('plants')]}")
        until("the used card is gone on P2", 5, lambda: (None if not any(q.get("held") for q in self.drops("P2")) else "still held", None))
        self.shots(f"{n}-friend-planted")

    def win(self, n, before):
        self.play_by_clicks(n)
        start = time.monotonic()
        while not self.lawn("P1").get("prizes"):
            if time.monotonic() - start > 240 or self.level("P1").get("gameStatus") != "InGame":
                raise Failure(f"vase {n}: no trophy ({self.level('P1').get('gameStatus')}, {len(self.pots('P1'))} vases, {self.zombies('P1')})")
            for r in range(5):
                self.soft("plant", lambda r=r: self.call("P1", "plant", type=901, row=r, col=0))
            left = self.pots("P1")
            if left and len(self.zombies("P1")) < 3:
                self.soft("break", lambda: self.call("P1", "break-pot", row=left[0][0], col=left[0][1]))
            time.sleep(1.0)
        time.sleep(4)
        prize = self.lawn("P1")["prizes"][0]
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        until("P2's save has the level", 20, lambda: (None if probe_win.read(clg.save_dir("P2"))["playerData.json"]["clgLevelCompleted"][n] else "not yet", None))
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
    todo = LEVELS if args.only is None else [int(x) for x in args.only.split(",") if x]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "vase-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    base.STEPS = {1: "launch", 2: "vases together"}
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
            Vases(out_dir).run(todo, args.win, args.allow_others, [])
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
        say("VASE RUN PASSED" if finished and clean else "VASE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
