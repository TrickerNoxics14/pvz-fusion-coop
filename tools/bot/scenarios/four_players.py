"""Four players: P1 (Alice, host) and P2 (Bob) are real copies; Carol and Dave are scripted players (fakepeer.LevelBot).
Level 2: card split four ways, everyone plants, a three-way race for one cell, Dave drops and rejoins, Carol drops and
the host continues without her.

  py -I tools/bot/scenarios/four_players.py [--allow-others] [--min-free-gb N]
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
import fakepeer  # noqa: E402
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
base.STEPS = {1: "launch", 2: "four players into level 2", 3: "everyone plants", 4: "three-way race", 5: "Dave drops and rejoins", 6: "Carol drops, continue", 7: "leave"}
PEASHOOTER, SUNFLOWER, CHERRY, WALLNUT = 0, 1, 2, 3
ALL = list(range(50))


class Four(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def plants(self, c="P1"):
        return sorted((p["type"], p["row"], p["col"], p.get("owner")) for p in self.call(c, "play").get("plants") or [])

    def at(self, row, col, c="P1"):
        return [p for p in self.plants(c) if p[1] == row and p[2] == col]

    def bot(self, name, picks):
        b = fakepeer.LevelBot("127.0.0.1", lvl.PORT, self.build_hash, name, lvl.PASSWORD, unlocked=ALL, picks=[(p, False) for p in picks])
        b.start()
        self.bots_extra.append(b)
        return b

    def reply(self, b, req, timeout=8):
        until(f"{b.name}'s reply {req}", timeout, lambda: (None if req in b.replies else "waiting", None))
        return b.replies[req]

    def four(self, min_free_gb, allow_others):
        self.bots_extra = []
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.build_hash = self.bots["P1"].status().get("buildHash")

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        time.sleep(0.3)
        carol = self.bot("Carol", [WALLNUT])
        time.sleep(0.5)
        dave = self.bot("Dave", [CHERRY])
        until("four players", 8, lambda: (lambda st: (None if len(st) == 4 else str(st), st))(mir.util.players_of(self.bots["P1"].status()) or []))
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda lv_: lv_.get("onCardScreen") and lv_.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=SUNFLOWER, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "start")
        until("Carol and Dave loaded", 10, lambda: (None if carol.level_seq and dave.level_seq else "waiting", None))
        say(f"      shares {carol.shares}")
        check(len(carol.shares) == 4 and all(v > 0 for v in carol.shares.values()), f"the card slots are split four ways ({carol.shares})")
        self.wait_level("P1 sees everyone ready", "P1", lambda lv_: len(lv_.get("players") or []) == 4 and all(p["ready"] for p in lv_.get("players") if p["id"] != 0), 10)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda lv_: lv_.get("gameStatus") == "InGame", 25)
        self.wait_level("P2 mirrors", "P2", lambda lv_: (lv_.get("mirror") or {}).get("friendOn") and lv_.get("gameStatus") == "InGame", 25)
        until("Carol and Dave started", 5, lambda: (None if carol.started and dave.started else "waiting", None))
        banks = self.call("P1", "play").get("banks") or {}
        check(sorted(banks) == ["1", "2", "3"], f"the host has packets for all three friends ({ {k: [p['type'] for p in v] for k, v in banks.items()} })")
        self.call("P1", "set-sun", sun=3000)

        self.step(3)
        r = carol.request(fakepeer.PLANT, WALLNUT, row=0, col=3)
        check(self.reply(carol, r) == "Ok", f"Carol's Wall-nut accepted ({carol.replies})")
        r = dave.request(fakepeer.PLANT, CHERRY, row=4, col=6)
        check(self.reply(dave, r) == "Ok", f"Dave's Cherry Bomb accepted ({dave.replies})")
        self.request(PEASHOOTER, 2, 2, "Ok")
        r = carol.request(fakepeer.PLANT, WALLNUT, row=0, col=4)
        check(self.reply(carol, r) == "Cooling", "Carol's second Wall-nut: Cooling (her own recharge)")
        r = carol.request(fakepeer.PLANT, CHERRY, row=0, col=4)
        check(self.reply(carol, r) == "NotYours", "Carol cannot use Dave's card: NotYours")
        time.sleep(1.0)
        owners = {(p[0], p[1], p[2]): p[3] for p in self.plants("P1")}
        check(owners.get((WALLNUT, 0, 3)) == 2 and owners.get((PEASHOOTER, 2, 2)) == 1, f"plants carry their owners ({owners})")
        self.soft("shot", lambda: self.shots("planted"))

        self.step(4)
        # Wait for everyone's card, then hold the host's requests and let three friends aim at one cell together.
        until("P2's card ready", 20, lambda: (None if (lambda k: k["cd"] >= k["fullCd"])(self.card("P2", PEASHOOTER)) else "cooling", None))
        until("Carol's and Dave's packets ready", 60, lambda: (None if all(p["cd"] >= p["fullCd"] for p in carol.packets + dave.packets) and carol.packets and dave.packets else "cooling", None))
        self.call("P1", "play-hold", on=1)
        rc = carol.request(fakepeer.PLANT, WALLNUT, row=3, col=4)
        rd = dave.request(fakepeer.PLANT, CHERRY, row=3, col=4)
        k = self.card("P2", PEASHOOTER)
        self.click("P2", k["x"], k["y"], wait=0.6)
        self.click("P2", play.COL_X(4), play.ROW_Y(3), wait=0.4)
        until("three requests wait on the host", 5, lambda: (None if self.call("P1", "play").get("heldMax", 0) >= 3 else str(self.call("P1", "play").get("heldMax")), None))
        n0 = self.reply_count()
        self.call("P1", "play-hold", on=0)
        got = [self.reply(carol, rc), self.reply(dave, rd)]
        until("P2's reply", 8, lambda: (None if self.reply_count() > n0 else "none", None))
        time.sleep(0.5)
        say(f"      race replies: Carol {got[0]}, Dave {got[1]}, P2 {self.play('P2').get('replies')}")
        check(len(self.at(3, 4)) == 1, f"exactly one plant at 3,4 ({self.at(3, 4)})")
        self.soft("shot", lambda: self.shots("race"))

        self.step(5)
        dave_id, had = dave.my_id, [p["type"] for p in dave.packets]
        dave.drop()
        until("P1 waits for Dave", 10, lambda: (lambda w: (None if w["for"] == ["Dave"] and w["timeScale"] == 0 else str(w), w))(self.call("P1", "waiting")))
        self.soft("shot", lambda: self.shots("dave-gone"))
        dave2 = self.bot("Dave", [])
        until("Dave back in the level", 15, lambda: (None if dave2.started else "waiting", None))
        until("P1 runs again", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.call("P1", "waiting")))
        until("Dave's packets back", 5, lambda: (None if dave2.packets else "none", None))
        check(CHERRY in had and [p["type"] for p in dave2.packets] == had, f"Dave has his own cards again ({dave2.packets}); he was player {dave_id}, now {dave2.my_id}")

        self.step(6)
        carol.drop()
        until("P1 waits for Carol", 10, lambda: (lambda w: (None if w["for"] == ["Carol"] else str(w), w))(self.call("P1", "waiting")))
        self.call("P1", "continue-without")
        until("P1 runs again", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.call("P1", "waiting")))
        time.sleep(1.5)
        a = sorted(p[:3] for p in self.plants("P1"))
        b = sorted(p[:3] for p in self.plants("P2"))
        check(a == b, f"P1 and P2 have the same plants (P1 {a}, P2 {b})")
        self.soft("shot", lambda: self.shots("end"))

        self.step(7)
        dave2.stop()
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)

    def stop_extra(self):
        for b in getattr(self, "bots_extra", []):
            try:
                b.stop()
            except Exception:  # noqa: BLE001
                pass


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "four-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    test = None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            test = Four(out_dir)
            test.four(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            if test:
                test.stop_extra()
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("FOUR RUN PASSED" if finished and clean else "FOUR RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
