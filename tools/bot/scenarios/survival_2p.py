"""Survival together: both pick cards, a round is played (zombies cleared by a test command), both pick again on the
host's next card screen, and the friend's lawn must match with the plants still standing. The friend's test save must
get no saved run of its own.

  py -I tools/bot/scenarios/survival_2p.py [--only 1,13] [--rounds 3] [--allow-others]
"""
import argparse
import datetime
import glob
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


def files(c):
    root = clg.save_dir(c)
    return {os.path.relpath(f, root): os.path.getsize(f) for f in glob.glob(os.path.join(root, "**", "*"), recursive=True) if os.path.isfile(f)}


class Survival(clg.Challenges):
    rounds = 3
    to_win = False

    def pick_and_start(self, label):
        self.wait_level(f"{label}: P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 90)
        time.sleep(1.5)
        shares = {p["id"]: p.get("share") for p in self.level("P1").get("players") or []}
        for c, wanted in (("P1", (20, 40)), ("P2", (20, 40))):   # the same two plants on both: the card prices can be compared
            for t in wanted:
                try:
                    self.call(c, "pick", plant=t, extra=False)
                except Exception as e:  # noqa: BLE001
                    say(f"      {c} pick {t}: {str(e)[:80]}")
        banks = {c: [k["type"] for k in self.call(c, "bank").get("cards") or [] if k] for c in COPIES}
        self.shots(f"{label}-picking")
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        self.mode_vote(label)
        self.invest_vote(label)
        self.start_modifier_vote(label)
        self.wait_level("P1 runs", "P1", lambda v: v.get("gameStatus") == "InGame", 40)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 40)
        time.sleep(2.0)
        return {"banks": banks, "shares": shares}

    def mode_vote(self, label):
        """Odyssey Investment (37, 38, 40): its Casual / Challenge box is voted on. The friend's own box goes, the vote box
        shows; one vote of two keeps it open; both for Challenge: the host's game takes Challenge, the box goes on both."""
        end = time.time() + 6
        while time.time() < end and not self.call("P1", "find-text", text="Challenge Mode"):
            time.sleep(0.5)
        if not self.call("P1", "find-text", text="Challenge Mode"):
            return
        # The game asks twice for Challenge: the first click shows the Hard Mode rules, the second takes it.
        for step, rules in ((1, "Investment Rules"), (2, "Hard Mode")):
            until(f"mode step {step}: the box shows {rules}", 10, lambda rules=rules: (None if self.call("P1", "find-text", text=rules) else "not yet", None))
            time.sleep(2.0)
            self.shots(f"{label}-mode-box-{step}")
            game_box = lambda c, rules=rules: [x for x in self.call(c, "find-text", text=rules) or [] if any("WarningMenu" in k for k in x.get("chain") or [])]
            until(f"mode step {step}: the friend's own box went (the vote box is theirs)", 8, lambda: (None if not game_box("P2") else "still there", None))
            until(f"mode step {step}: the friend reads the rules in the vote box", 8, lambda rules=rules: (None if self.call("P2", "find-text", text=rules) else "not yet", None))
            v = self.call("P2", "vote", option=1)
            check(v.get("ballot") == 2, f"mode step {step}: the friend votes on the mode ({v})")
            time.sleep(1.5)
            self.shots(f"{label}-mode-voting-{step}")
            check(bool(game_box("P1")), f"mode step {step}: one vote of two, the box stays")
            self.call("P1", "vote", option=1)
            time.sleep(3.5)
        until("the mode box went on the host", 10, lambda: (None if not self.call("P1", "find-text", text="Challenge Mode") else "open", None))
        self.mode_taken = "challenge"

    def start_modifier_vote(self, label):
        """A modifier pick when the round starts (Odyssey Black Gargantuar Route, 40): both vote for the first card."""
        end = time.time() + 4
        while time.time() < end and not self.call("P2", "find-text", text="Vote for a modifier"):
            time.sleep(0.5)
        if not self.call("P2", "find-text", text="Vote for a modifier"):
            return
        self.shots(f"{label}-start-modifier")
        self.call("P2", "vote", option=0)
        time.sleep(1.0)
        self.call("P1", "vote", option=0)
        until("the start modifier vote ended", 12, lambda: (None if not self.call("P2", "find-text", text="Vote for a modifier") else "open", None))

    def invest_vote(self, label):
        """Odyssey Investment, round 2: the investment cards are voted on (the friend's own menu goes, its vote box shows
        the host's cards); one vote of two keeps the menu; both pick the first card: the host's game takes it."""
        end = time.time() + 5
        while time.time() < end and not self.call("P1", "find-text", text="Investment Modifiers"):
            time.sleep(0.5)
        if not self.call("P1", "find-text", text="Investment Modifiers"):
            return
        time.sleep(2.0)
        self.shots(f"{label}-invest")
        menu = lambda c: [x for x in self.call(c, "find-text", text="Reroll") or [] if any("TravelInvestMenu" in k for k in x.get("chain") or [])]
        until("invest: the friend's own menu went", 8, lambda: (None if not menu("P2") else "still there", None))
        v = self.call("P2", "vote", option=0)
        check(v.get("ballot", 0) >= 2, f"invest: the friend votes ({v})")
        time.sleep(1.5)
        self.shots(f"{label}-invest-voting")
        check(bool(menu("P1")), "invest: one vote of two, the menu stays")
        self.call("P1", "vote", option=0)
        until("invest: the menu went on the host", 12, lambda: (None if not menu("P1") else "open", None))

    def one(self, n):
        row = {"n": n, "rounds": []}
        before = files("P2")
        for c, colour in (("P1", 7), ("P2", 4)):   # different colours, so the vote's dots can be told apart
            self.call(c, "lobby-open")
            self.call(c, "lobby-set", cursorColour=colour)
            self.call(c, "lobby-close")
        self.call("P1", "enter-level", type=3, number=n, timeout_s=60)
        for r in range(1, (15 if self.to_win else self.rounds) + 1):
            info = self.pick_and_start(f"{n}-r{r}")
            info["lawn"] = self.same(f"round {r} start")
            # The price on each friend card is the host's (its packet's cost; Challenge mode raises it on the host's game only).
            fb = {(k.get("type"), bool(k.get("extra"))): k.get("cost") for k in self.call("P2", "bank").get("cards") or [] if k and k.get("type", 0) > 0}
            fp = {(k.get("type"), bool(k.get("extra"))): k.get("cost") for k in self.call("P2", "packets") or []}
            both = [k for k in fb if k in fp]
            diff = {k: (fb[k], fp[k]) for k in both if fb[k] != fp[k]}
            info["prices"] = {"checked": len(both), "differ": diff}
            check(len(both) > 0 and not diff, f"round {r}: the friend's card prices are the host's ({len(both)} checked, differ {diff})")
            self.call("P1", "set-sun", sun=3000)
            self.soft("plant", lambda r=r: self.call("P1", "plant", type=1, row=0, col=(r - 1) % 5))
            time.sleep(0.8)
            # The friend plants by its own clicks in every round.
            cards = [k for k in self.call("P2", "bank").get("cards") or [] if k]
            n0, ok = self.reply_count(), (self.play("P2").get("replies") or {}).get("Ok", 0)
            self.click("P2", cards[0]["x"], cards[0]["y"], wait=0.6)
            self.click("P2", play.COL_X(3 + (r - 1) % 4), play.ROW_Y(1 + ((r - 1) // 4) % 3), wait=0.8)
            until("the friend's planting is answered", 8, lambda: (None if self.reply_count() > n0 else "none", None))
            info["friendPlanted"] = (self.play("P2").get("replies") or {}).get("Ok", 0) > ok
            info["after"] = self.same(f"round {r} after planting")
            h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
            info["sync"] = [f.get("mismatchesSent"), h.get("hostMismatches"), f.get("failedCreates")]
            check(not any(info["sync"]), f"round {r}: no sync mismatch {info['sync']}")
            self.shots(f"{n}-r{r}-playing")
            row["rounds"].append(info)
            say(f"      round {r}: {info}")
            if r == self.rounds and not self.to_win:
                break
            self.call("P1", "timescale", value=8.0)
            start = time.monotonic()
            while not self.level("P1").get("onCardScreen"):
                if self.to_win and self.call("P1", "lawn").get("prizes"):
                    break
                if time.monotonic() - start > 200 or self.level("P1").get("gameStatus") not in ("InGame", "InInterlude", "Selecting"):
                    raise Failure(f"round {r} did not end ({self.level('P1').get('gameStatus')})")
                self.soft("kill", lambda: self.call("P1", "kill-zombies"))
                time.sleep(1.0)
                if self.level("P1").get("gameStatus") == "InInterlude":
                    time.sleep(2.0)
                    self.shots(f"{n}-r{r}-cards")
                    v = self.call("P2", "vote", option=1)
                    if v.get("ballot"):
                        time.sleep(1.5)
                        self.shots(f"{n}-r{r}-voting")
                        still = self.level("P1").get("gameStatus") == "InInterlude" and not self.level("P1").get("onCardScreen")
                        check(still, "one vote of two: the card stays open")
                        # Round 1: both want card 2. Later: a tie, the host's card wins.
                        self.call("P1", "vote", option=1 if r == 1 else 0)
                        time.sleep(1.0)
                        self.shots(f"{n}-r{r}-both-voted")
                        time.sleep(3.0)
                        p = {"picked": True, "points": self.call("P1", "travel-pick").get("points")}
                    else:
                        p = {"picked": False}
                    if self.call("P1", "shop", look=1).get("open"):   # the Rush shop: both vote to close
                        time.sleep(1.5)
                        self.shots(f"{n}-r{r}-shop")
                        if r == 1:   # first buy item 4 together, then close
                            say(f"      buy vote: friend {self.call('P2', 'shop', option=4)}")
                            time.sleep(1.0)
                            self.shots(f"{n}-r{r}-shop-dots")
                            self.call("P1", "shop", option=4)
                            time.sleep(4.0)
                            self.shots(f"{n}-r{r}-shop-bought")
                        say(f"      shop: friend {self.call('P2', 'shop')}")
                        time.sleep(1.0)
                        self.call("P1", "shop")
                        time.sleep(4.0)
                        say(f"      shop closed: {not self.call('P1', 'shop', look=1).get('open')}")
                    if p.get("picked"):
                        time.sleep(2.0)
                        say(f"      modifier taken; points host {p['points']}, friend {self.call('P2', 'travel-pick').get('points')}")
                        self.shots(f"{n}-r{r}-after-pick")
                        if self.level("P1").get("gameStatus") == "InInterlude" and not self.level("P1").get("onCardScreen"):
                            say(f"      closing the shop: {self.call('P1', 'travel-pick', close=1)}")
                            time.sleep(2.0)
            self.call("P1", "timescale", value=1.0)
            if self.to_win and self.call("P1", "lawn").get("prizes"):
                time.sleep(4)
                prize = self.call("P1", "lawn")["prizes"][0]
                self.call("P1", "fake-click", x=prize["x"], y=prize["y"])
                done = lambda c: bool(probe_win.read(clg.save_dir(c))["playerData.json"]["survivalLevelCompleted"][n])
                until("both saves have the survival level", 20, lambda: (None if done("P1") and done("P2") else f"{done('P1')}/{done('P2')}", None))
                say(f"      WON after round {r}, saved for both")
                break
        after = files("P2")
        row["friendNewFiles"] = sorted(f for f in set(after) - set(before) if "playerData" not in f)
        check(not row["friendNewFiles"], f"the friend's save got no new files ({row['friendNewFiles']})")
        return {"n": n, "rounds": len(row["rounds"]), "friendPlanted": [x["friendPlanted"] for x in row["rounds"]],
                "lawn": [x["after"] for x in row["rounds"]], "hostNewSaveFiles": None}

    def leave_level(self):
        # The game itself reloads a Survival level each round, so the bot's own-board teardown does not apply.
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.soft("lobby", lambda: self.wait_level("P2 back in the lobby", "P2", lambda v: v.get("phase") not in ("Picking", "Started"), 10))


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", default="1")
    ap.add_argument("--rounds", type=int, default=3)
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--win", action="store_true", help="play rounds until the trophy")
    args = ap.parse_args(argv)
    todo = [int(x) for x in args.only.split(",") if x]
    Survival.rounds = args.rounds
    Survival.to_win = args.win
    out_dir = os.path.join(base.ROOT, "scenario-runs", "survival-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    base.STEPS = {1: "launch", 2: "survival"}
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
            Survival(out_dir).run(todo, None, args.allow_others, [])
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
            # The test copies' saves exactly as before: Survival writes a saved run for the host.
            for c in COPIES:
                if clean:
                    shutil.rmtree(clg.save_dir(c))
                    shutil.copytree(kept[c], clg.save_dir(c))
        say("SURVIVAL RUN PASSED" if finished and clean else "SURVIVAL RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
