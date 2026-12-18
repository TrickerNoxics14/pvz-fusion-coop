"""Forces co-op (test copies only) on levels that are still solo and records how each one mirrors: does it start for
both, who has cards, do the lawns agree after playing, can the friend plant by clicking.

  py -I tools/bot/scenarios/trial_2p.py --only 64,68 --allow-others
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
import challenge_2p as clg  # noqa: E402

play, mir, lvl, base = clg.play, clg.mir, clg.lvl, clg.base
COPIES = clg.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure


HOST_PICKS = {40, 41, 72, 73, 84, 85, 88, 113, 121, 130, 159, 170, 196}   # LevelEligibility.HostPicks (challenges)
LEVEL_TYPE = [1]   # the game's level type: 1 challenge (default), 3 survival / Travel ...


class Trial(clg.Challenges):
    out_json = os.path.join(os.environ.get("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF_MP"), "trial-levels.json")

    def one(self, n):
        row = {"n": n}
        self.call("P1", "enter-level", type=LEVEL_TYPE[0], number=n, timeout_s=60)
        started = lambda v: v.get("gameStatus") == "InGame" and (v.get("mirror") or {}).get("friendOn")
        end = time.time() + 35
        while time.time() < end:
            p1, p2 = self.level("P1"), self.level("P2")
            if p1.get("onCardScreen") and p2.get("onCardScreen") and p2.get("phase") == "Picking":
                time.sleep(1.0)
                row["picked"] = []
                for c, wanted in (("P1", (1, 3)), ("P2", (0, 5))):
                    for t in wanted:
                        try:
                            self.call(c, "pick", plant=t, extra=False)
                            row["picked"].append(f"{c}:{t}")
                        except Exception:  # noqa: BLE001
                            pass
                self.call("P2", "start")
                time.sleep(1.5)
                self.call("P1", "start")
                break
            if (LEVEL_TYPE[0] == 9 or LEVEL_TYPE[0] == 1 and n in HOST_PICKS) and p1.get("onCardScreen") and not p2.get("onCardScreen") and time.time() > end - 28:
                # The Gods levels (LevelEligibility.HostPicks): the host picks alone, friends wait and join when the level starts.
                row["picked"] = []
                for t in (p1.get("library") or [1, 3])[:2]:   # the Gods levels offer a fixed list; other cards are refused
                    try:
                        self.call("P1", "pick", plant=t, extra=False)
                        row["picked"].append(f"P1:{t}")
                    except Exception:  # noqa: BLE001
                        pass
                self.call("P1", "start")
                break
            if started(p2):
                break
            time.sleep(1.0)
        self.wait_level("P2 mirrors", "P2", started, 30)
        time.sleep(3.0)
        self.shots(f"{n}-start")
        row["banks"] = {c: len([k for k in self.call(c, "bank").get("cards") or [] if k]) for c in COPIES}
        self.soft("sun", lambda: self.call("P1", "set-sun", sun=3000))
        for r, c in ((0, 1), (3, 2)):
            self.soft("plant", lambda r=r, c=c: self.call("P1", "plant", type=0, row=r, col=c))
        self.call("P1", "timescale", value=4.0)
        time.sleep(12)
        self.call("P1", "timescale", value=1.0)
        time.sleep(2.0)
        self.shots(f"{n}-playing")
        row["status"] = [self.level("P1").get("gameStatus"), self.level("P2").get("gameStatus")]
        try:
            row["lawn"] = self.same("after playing")
        except Exception as e:  # noqa: BLE001
            row["lawnDiffers"] = str(e)[:300]
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        row["sync"] = [f.get("mismatchesSent"), h.get("hostMismatches"), f.get("failedCreates")]
        # The friend's own clicks: first card, a few cells.
        cards = [k for k in self.call("P2", "bank").get("cards") or [] if k]
        row["friendPlanted"] = None
        if cards and row["status"] == ["InGame", "InGame"]:
            before = len(self.play("P1").get("plants") or [])
            k = next((q for q in cards if q["cd"] >= q["fullCd"]), cards[0])
            # Free cells only (the host's plants are on the lawn already: a click on one is answered Occupied).
            taken = {(q["row"], q["col"]) for q in self.play("P1").get("plants") or []}
            # The game's own answer per cell (CreatePlant.CheckBox): level objects (graves, stones) also refuse a plant.
            ok = lambda r, c: (r, c) not in taken and self.call("P1", "can-plant", type=0, row=r, col=c).get("ok", True)
            free = [(r, c) for c in (8, 7, 6, 5) for r in range(5) if ok(r, c)][:6]
            for r, c in free:
                self.click("P2", k["x"], k["y"], wait=0.6)
                self.click("P2", play.COL_X(c), play.ROW_Y(r), wait=1.0)
                if len(self.play("P1").get("plants") or []) > before:
                    break
            row["friendPlanted"] = len(self.play("P1").get("plants") or []) > before
        # The friend's glove: move one plant to a free cell; both lawns must then agree.
        row["friendGlove"] = None
        plants = self.play("P2").get("plants") or []
        if plants and row["status"] == ["InGame", "InGame"]:
            taken = {(q["row"], q["col"]) for q in plants}
            tries = [(q, col) for q in plants for col in (3, 4, 5, 2) if (q["row"], col) not in taken]
            for q, col in tries[:4]:
                self.call("P2", "play-move", id=q["id"], row=q["row"], col=col)
                time.sleep(2.0)
                now = self.play("P1").get("plants") or []
                row["friendGlove"] = any(k["row"] == q["row"] and k["col"] == col and k["type"] == q["type"] for k in now)
                if row["friendGlove"]:
                    break
            self.shots(f"{n}-glove")
            try:
                self.same("after the glove")
            except Exception as e:  # noqa: BLE001
                row["gloveDiffers"] = str(e)[:300]
            row["replies"] = self.play("P2").get("replies")
        with open(self.out_json, "a", encoding="utf-8") as out:
            out.write(json.dumps(row) + "\n")
        return row


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--real", action="store_true", help="as players get it: no forced co-op")
    ap.add_argument("--only", required=True)
    ap.add_argument("--type", type=int, default=1, help="level type (1 challenge, 3 survival and Travel)")
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    if not args.real:
        os.environ["FUSIONMP_TRIAL"] = "1"
    todo = [int(x) for x in args.only.split(",") if x]
    LEVEL_TYPE[0] = args.type
    out_dir = os.path.join(base.ROOT, "scenario-runs", "trial-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    base.STEPS = {1: "launch", 2: "trial"}
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Trial(out_dir).run(todo, None, args.allow_others, [])
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("TRIAL RUN PASSED" if finished and clean else "TRIAL RUN FAILED")
    return 0


if __name__ == "__main__":
    sys.exit(main())
