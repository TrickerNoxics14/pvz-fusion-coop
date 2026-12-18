"""Plain challenges together: every one is loaded by a host and a friend, picked, started and played for a few seconds;
the lawns must agree. With --win N, that challenge is played to the trophy and both test saves are compared.

  py -I tools/bot/scenarios/challenge_2p.py [--only 13,31,162] [--win 30] [--allow-others]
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
import play_2p as play  # noqa: E402
import probe_win  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
base.STEPS = {1: "launch", 2: "challenges together"}
PLAIN = [13, 14, 16, 18, 27, 33, 57, 87, 28, 29, 30, 34, 37, 44, 58, 59, 62, 78, 82, 150, 160,
         7, 10, 19, 22, 31, 32, 54, 55, 74, 75, 128, 162]


def save_dir(c):
    return os.path.join(base.ROOT, c, "UserData", "FusionMP", "TestSave")


class Challenges(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def still(self, c):
        """What must stand the same on both lawns: plants and grave-like items."""
        lawn = self.call(c, "lawn")
        # Quarter-unit places: an animated plant's height differs a little between two screens (31).
        return (sorted((p.get("type"), p.get("x", 0), p.get("y", 0)) for p in lawn.get("plants") or []),
                sorted((g.get("class"), g.get("row"), g.get("col")) for g in lawn.get("gridItems") or []))

    def same(self, label):
        def probe():
            a, b = self.still("P1"), self.still("P2")
            near = len(a[0]) == len(b[0]) and all(p[0] == q[0] and abs(p[1] - q[1]) < 0.3 and abs(p[2] - q[2]) < 0.3 for p, q in zip(a[0], b[0]))
            return (None if near and a[1] == b[1] else f"host {a}, friend {b}"[:280], a)
        a, _ = until(f"{label}: both lawns agree", 6, probe)
        return len(a[0]), len(a[1])

    def enter(self, n, row):
        self.call("P1", "enter-level", type=1, number=n, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        time.sleep(1.5)
        banks = {c: [k for k in self.call(c, "bank").get("cards") or [] if k] for c in COPIES}
        row["dealt"] = {c: [k["type"] for k in banks[c]] for c in COPIES}
        if row["n"] in (15, 17):   # Plant Gacha: each player has their own gift box
            check(row["dealt"] == {"P1": [256], "P2": [256]}, f"a gift box each ({row['dealt']})")
        else:
            check(not (set(row["dealt"]["P1"]) & set(row["dealt"]["P2"])), f"no card is in both banks ({row['dealt']})")
        row["share"] = {p["id"]: p.get("share") for p in self.level("P1").get("players") or []}
        for c, wanted in (("P1", (1, 3)), ("P2", (0, 5))):
            for t in wanted:
                try:
                    self.call(c, "pick", plant=t, extra=False)
                except Exception as e:  # noqa: BLE001
                    row.setdefault("pickRefused", []).append(f"{c} {t}: {str(e)[:60]}")
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda v: v.get("gameStatus") == "InGame", 30)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)

    click_test = False

    def friend_click(self, row):
        """The friend plants by its own clicks: what appears on the host's lawn."""
        self.call("P1", "set-sun", sun=3000)
        time.sleep(1.0)
        cards = [k for k in self.call("P2", "bank").get("cards") or [] if k]
        before = {(p["type"], p["row"], p["col"]) for p in self.play("P1").get("plants") or []}
        n0 = self.reply_count()
        if row["n"] == 42:   # seed rain: take a fallen card by clicking it, then plant it
            until("a fallen card on P2", 40, lambda: (None if self.call("P2", "lawn").get("drops") else "none", None))
            d = self.call("P2", "lawn")["drops"][0]
            self.click("P2", d["x"], d["y"], wait=0.8)
            until("the host gave the card", 8, lambda: (None if self.reply_count() > n0 else "none", None))
            for i, (r, c) in enumerate(((2, 3), (1, 3), (0, 4), (3, 4))):   # land or water, whatever the plant needs
                if i:   # a refused card was set down: pick it up again
                    again = [q for q in self.call("P2", "lawn").get("drops") or [] if q["plantType"] == d["plantType"] and not q["held"]]
                    self.click("P2", again[-1]["x"], again[-1]["y"], wait=0.8)
                n1, ok = self.reply_count(), (self.play("P2").get("replies") or {}).get("Ok", 0)
                self.click("P2", play.COL_X(c), play.ROW_Y(r), wait=0.8)
                until("the host answered the planting", 8, lambda: (None if self.reply_count() > n1 else "none", None))
                if (self.play("P2").get("replies") or {}).get("Ok", 0) > ok:
                    break
            else:
                raise Failure("the friend could not plant the fallen card anywhere")
            row["click"] = {"drop": d["plantType"], "replies": self.play("P2").get("replies")}
            return
        if not cards:
            row["click"] = "no card"
            return
        k = next((q for q in cards if q["cd"] >= q["fullCd"]), cards[0])
        for r, c in ((1, 3), (0, 4), (0, 6), (4, 6)):   # a pool map has water where a lawn has rows
            self.click("P2", k["x"], k["y"], wait=0.6)
            self.click("P2", play.COL_X(c), play.ROW_Y(r), wait=1.0)
            if {(p["type"], p["row"], p["col"]) for p in self.play("P1").get("plants") or []} - before:
                break
        after = {(p["type"], p["row"], p["col"]) for p in self.play("P1").get("plants") or []}
        row["click"] = {"card": k["type"], "reply": self.play("P2").get("lastText") if self.reply_count() > n0 else "no request", "new": sorted(after - before)}
        row["after_click"] = self.same("after the friend's click")

    def one(self, n):
        row = {"n": n}
        self.enter(n, row)
        time.sleep(2.0)
        row["banks"] = {c: [(k["type"], round(k.get("x", 0), 1)) for k in self.call(c, "bank").get("cards") or [] if k] for c in COPIES}
        row["start"] = self.same("at the start")
        self.shots(f"{n}-start")
        self.call("P1", "set-sun", sun=3000)
        for r, c, t in ((0, 1, 0), (2, 1, 0), (3, 2, 0)):
            self.soft("plant", lambda r=r, c=c, t=t: self.call("P1", "plant", type=t, row=r, col=c))
        self.call("P1", "timescale", value=1.0 if n in (164, 171) else 4.0)   # these two are lost quickly
        time.sleep(8 if n in (164, 171) else 12)
        self.call("P1", "timescale", value=1.0)
        time.sleep(2.0)
        row["later"] = self.same("after playing")
        self.shots(f"{n}-playing")
        if self.click_test:
            self.friend_click(row)
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        row["sync"] = {"friendSent": f.get("mismatchesSent"), "host": h.get("hostMismatches"), "failedCreates": f.get("failedCreates"),
                       "zombies": [len(self.call(c, "lawn").get("zombies") or []) for c in COPIES]}
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({row['sync']})")
        return row

    def leave_level(self):
        try:
            self.call("P1", "to-menu")
        except RuntimeError as e:
            if "not a board the mod entered" not in str(e):
                raise
            say(f"  note: {e}; using the game's own Main Menu button")
            self.soft("main menu", lambda: self.call("P1", "main-menu"))
            time.sleep(2.0)
            if self.call("P1", "status").get("scene") != "MainMenu" and self.level("P1").get("gameStatus") != "OutGame":
                # a level the mod did not enter has no card screen: leave as a player does, through the pause menu
                for op in ("open", "quit", "confirm-quit"):
                    self.soft("pause " + op, lambda op=op: self.call("P1", "guest-pause", op=op))
                    time.sleep(1.5)
        self.wait_level("P2 back in the lobby", "P2", lambda v: v.get("phase") not in ("Picking", "Started") and v.get("gameStatus") != "Selecting", 30)
        time.sleep(2.5)

    def win(self, n, before):
        row = {"n": n}
        self.enter(n, row)
        cells = [(r, c) for c in (0, 1, 3, 4, 5, 2, 6) for r in range(5)]
        self.call("P1", "timescale", value=4.0)
        start, i = time.monotonic(), 0
        while not self.call("P1", "lawn").get("prizes"):
            if time.monotonic() - start > 420 or self.level("P1").get("gameStatus") != "InGame":
                raise Failure(f"challenge {n}: no trophy ({self.level('P1').get('gameStatus')})")
            self.call("P1", "set-sun", sun=5000)
            r, c = cells[i % len(cells)]
            i += 1
            self.soft("plant", lambda r=r, c=c: self.call("P1", "plant", type=(901, 914, 910)[c % 3], row=r, col=c))
            time.sleep(0.5)
        self.call("P1", "timescale", value=1.0)
        time.sleep(4)
        prize = self.call("P1", "lawn")["prizes"][0]
        self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
        until("P2's save has the challenge", 20, lambda: (None if probe_win.read(save_dir("P2"))["playerData.json"]["clgLevelCompleted"][n] else "not yet", None))
        time.sleep(6)
        self.shots(f"{n}-won")
        for c in COPIES:
            out = []
            probe_win.diff(before[c], probe_win.read(save_dir(c)), "", out)
            say(f"      {c} save changes: {out}")

    def run(self, todo, win, allow_others, results):
        self.step(1)
        floor = os.environ.get("FUSIONMP_MIN_FREE_GB")   # the memory floor the newer scenarios take (--min-free-gb)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", floor] if floor else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        before = {c: probe_win.read(save_dir(c)) for c in COPIES}
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.step(2)
        failed = []
        for n in todo:
            try:
                row = self.one(n)
                say(f"CHALLENGE {n} OK {row}")
            except Exception as e:  # noqa: BLE001
                row = {"n": n, "error": str(e)[:300]}
                failed.append(n)
                say(f"CHALLENGE {n} FAILED {e}")
                self.soft("shot", lambda: self.shots(f"{n}-failed"))
            results.append(row)
            with open(os.path.join(self.out, "challenges.json"), "w", encoding="utf-8") as f:
                json.dump(results, f, ensure_ascii=False)
            self.leave_level()
        if win is not None:
            self.win(win, before)
            self.leave_level()
        say(f"RESULT {len(todo) - len(failed)} of {len(todo)} passed; failed {failed}")
        self.assert_isolated(COPIES)
        check(not failed, "every challenge passed")


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", help="comma separated level numbers ('' for none)")
    ap.add_argument("--win", type=int)
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--click", action="store_true", help="the friend also plants by clicking")
    args = ap.parse_args(argv)
    Challenges.click_test = args.click
    todo = PLAIN if args.only is None else [int(x) for x in args.only.split(",") if x]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "challenge-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    kept = {c: os.path.join(out_dir, "kept-save-" + c) for c in COPIES}
    for c in COPIES:
        shutil.copytree(save_dir(c), kept[c])   # the test copies' saves, put back after the run
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Challenges(out_dir).run(todo, args.win, args.allow_others, [])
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
                        shutil.copy2(src, os.path.join(save_dir(c), os.path.relpath(src, kept[c])))
        say("CHALLENGE RUN PASSED" if finished and clean else "CHALLENGE RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
