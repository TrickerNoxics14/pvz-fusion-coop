"""A whole level played together: P1 hosts (helped by free bot-planted Peashooters), P2 plants through its own game's
clicks until the level is won or lost (at most --minutes). Records what the host answered, any lawn difference between
the copies, mismatches and errors; screenshots every 30 s.

  py -I tools/bot/scenarios/play_level.py --level N [--allow-others] [--minutes 5]
"""
import argparse
import datetime
import json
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
base.STEPS = {1: "launch", 2: "enter the level", 3: "play it", 4: "leave"}


def plant_set(play_state):
    return sorted((p["type"], p["row"], p["col"]) for p in play_state.get("plants") or [])


class Level(play.Play):
    def run(self, level, minutes, min_free_gb, allow_others):
        say(); say(f"--- step 1: launch (level {level})")
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        say(f"--- step 2: P1 hosts, P2 joins, level {level}")
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=level, timeout_s=60)
        p1 = self.wait_level("P1 on the card screen", "P1", lambda lv: lv.get("onCardScreen"), 60)
        p2 = self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        lib1 = [int(x) for x in p1.get("library") or []]
        lib2 = [int(x) for x in p2.get("library") or []]
        say(f"      libraries: P1 {lib1}; P2 {lib2}")
        mine = [t for t in (1,) if t in lib1]                   # host: Sunflower
        theirs = [t for t in (0, 3) if t in lib2]               # friend: Peashooter, Wall-nut
        theirs += [t for t in lib2 if t not in theirs and t not in mine][: max(0, 3 - len(theirs))]
        for c, picks in (("P1", mine), ("P2", theirs)):
            for t in picks:
                self.soft(f"{c} pick {t}", lambda c=c, t=t: say(f"      {c} pick {t}: {self.call(c, 'pick', plant=t, extra=False)}"))
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 25)
        self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 25)

        say(f"--- step 3: play (at most {minutes} min)")
        self.call("P1", "set-sun", sun=3000)
        start = time.monotonic()
        next_help = next_shot = 0.0
        diff_run = 0
        worst_diff = None
        result = "time up"
        cell_i = 0
        cells = [(r, c) for c in (3, 4, 5, 2, 6) for r in range(5)]
        while time.monotonic() - start < minutes * 60:
            el = time.monotonic() - start
            if el >= next_help:
                next_help = el + 12
                made = 0
                for r in range(6):
                    for c in (0, 1):
                        try:
                            made += 1 if self.call("P1", "plant", type=0, row=r, col=c).get("made") else 0
                        except Exception:  # noqa: BLE001 - off the lawn or water: not this test's subject
                            pass
                self.call("P1", "set-sun", sun=3000)
            bank = self.call("P2", "bank")
            ready = [k for k in bank.get("cards") or [] if k and k["cd"] >= k["fullCd"]]
            if ready:
                k = ready[0]
                r, c = cells[cell_i % len(cells)]
                cell_i += 1
                self.click("P2", k["x"], k["y"], wait=0.4)
                self.click("P2", COL_X(c), ROW_Y(r), wait=0.3)
            else:
                time.sleep(1.0)
            s1, s2 = self.play("P1"), self.play("P2")
            a, b = plant_set(s1), plant_set(s2)
            diff_run = diff_run + 1 if a != b else 0
            if diff_run >= 3 and worst_diff is None:
                worst_diff = {"t": round(el), "only_host": sorted(set(a) - set(b)), "only_friend": sorted(set(b) - set(a))}
                say(f"      LAWN DIFFERS for 3 samples: {worst_diff}")
                self.soft("shot", lambda: self.shots("differs"))
            lawn1 = self.call("P1", "lawn")
            if el >= next_shot:
                next_shot = el + 30
                self.soft("shot", lambda el=el: self.shots(f"{int(el):03d}s"))
            if lawn1.get("prizes"):
                result = "won"
                time.sleep(2)
                say(f"      P2 trophy: {bool(self.call('P2', 'lawn').get('prizes'))}")
                self.soft("shot", lambda: self.shots("won"))
                break
            if self.level("P1").get("gameStatus") != "InGame":
                result = "lost or ended: " + str(self.level("P1").get("gameStatus"))
                self.soft("shot", lambda: self.shots("ended"))
                break

        p2s = self.play("P2")
        lawn2 = self.call("P2", "lawn")
        m1 = (self.level("P1").get("mirror") or {})
        m2 = (self.level("P2").get("mirror") or {})
        say(f"RESULT level {level}: {result} after {time.monotonic() - start:.0f} s; P2 sent {p2s.get('requestsSent')} replies {p2s.get('replies')} refused here {p2s.get('refusedHere')}")
        say(f"RESULT level {level}: mismatches P2 {m2.get('mismatchesSent')} P1 {m1.get('hostMismatches')}; failed creates {m2.get('failedCreates')}; "
            f"P2 own creates skipped {lawn2.get('createsSkipped')}; lawn difference {worst_diff}")

        say("--- step 4: leave")
        self.soft("to menu", self.to_menu_both)
        self.assert_isolated(COPIES)


def main(argv=None):
    # Probe hooks off unless asked for: with them level 31 froze 2 runs in 6, without them 0 in 5 (2026-12-03).
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser(description="A whole co-op level on two copies.")
    ap.add_argument("--level", type=int, required=True)
    ap.add_argument("--minutes", type=float, default=5)
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(os.path.join(base.ROOT, "scenario-runs", f"level{args.level}-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say(f"REFUSED: {base.DIRTY_FLAG} exists; run launch.ps1 -Kill and owner-save.ps1 -Compare first.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Level(out_dir).run(args.level, args.minutes, args.min_free_gb, args.allow_others)
            finished = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("LEVEL RUN FINISHED" if finished and clean else "LEVEL RUN STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
