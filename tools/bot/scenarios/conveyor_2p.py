"""A conveyor level together (27, 36 or 45) on one shared belt (owner 2026-12-05, commit 1bceb68): both players see
the same cards and whoever uses one first takes it. P2 plants a card with its own clicks (it leaves both belts), the
belt fills only to the game's own limit, P2 leaves and rejoins to the same belt, then the host goes on without it and
keeps every card. (Until 2026-12-08 this test still expected the older design, cards dealt to the players in turn.)

  py -I tools/bot/scenarios/conveyor_2p.py [--level N] [--allow-others] [--min-free-gb N]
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
INSTANT = {2, 16}   # Cherry Bomb, Jalapeno: used up the moment they land
base.STEPS = {1: "launch", 2: "conveyor level together", 3: "one shared belt", 4: "friend plants", 5: "a full belt",
              6: "leave and rejoin", 7: "continue without", 8: "leave"}


class Conveyor(play.Play):
    used_spots = set()

    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def deal(self):
        return {k: [tuple(x) for x in v] for k, v in (self.call("P1", "belt").get("deal") or {}).items()}

    def belt(self, c):
        return [(x["id"], x["plantType"]) for x in self.call(c, "belt").get("cards") or [] if x and not x.get("special")]   # special cards (Element levels) are no plant cards and no part of the deal

    def friend(self, d=None):
        """P2's entry in the deal (its number changes when it rejoins)."""
        d = d or self.deal()
        return next((v for k, v in d.items() if k != "0"), None)

    def belts_match(self, label):
        """Both belts and the host's shared pool hold the same cards. Returns the host's belt."""
        def probe():
            d = self.deal()
            h, f, pool, theirs = self.belt("P1"), self.belt("P2"), d.get("0") or [], self.friend(d)
            ok = sorted(h) == sorted(f) == sorted(pool) and (theirs is None or sorted(theirs) == sorted(pool))
            return (None if ok else f"P1 {h}; P2 {f}; pool {pool}; friend's view {theirs}", h)
        v, _ = until(f"{label}: both belts show the same shared cards", 10, probe)
        # A belt card carries the game's DroppedCard part: it must never come back as a lawn drop on a friend (2026-12-09:
        # the friend drew a second, unmasked copy of every belt card on top of its belt, with a "1" on each).
        # A real card on the lawn (a Defence card drops one) is the host's and is mirrored: both lawns list the same cards.
        def loose(c):
            return sorted(d["plantType"] for d in self.call(c, "lawn").get("drops") or [] if d.get("parent") != "Content")
        def same_lawn():
            h, f = loose("P1"), loose("P2")
            return (None if h == f else f"host {h}, friend {f}", (h, f))
        (h, f), _ = until(f"{label}: no copy of a belt card lying outside the belt (lawn cards: host {loose('P1')})", 5, same_lawn)
        return v

    def plant_friend_card(self, cols=(1, 2, 3, 4, 0)):
        """P2 clicks its first card and then spots on the lawn until the host accepts one. Returns (id, plant)."""
        # Returned cards slide in as a pile: click only once the first one has stopped and stands clear.
        def settled():
            a = self.call("P2", "belt").get("cards") or []
            time.sleep(0.6)
            b = self.call("P2", "belt").get("cards") or []
            ok = a and b and a[0]["id"] == b[0]["id"] and abs(a[0]["x"] - b[0]["x"]) < 0.02 and all(abs(k["x"] - b[0]["x"]) > 0.7 for k in b[1:])
            return (None if ok else str([(k["id"], k["x"]) for k in b]), b[0] if b else None)
        card, secs = until("P2's first card has settled", 40, settled)
        say(f"      first card settled after {secs:.1f} s")
        ids0 = {p["id"] for p in self.call("P1", "play").get("plants") or []}
        spots = [(play.COL_X(c), y) for c in cols for y in (2.6, 1.2, -0.2, -1.6, -3.0, -4.2)]
        spots = [s for s in spots if s not in self.used_spots]
        for x, y in spots:
            now = next((k for k in self.call("P2", "belt").get("cards") or [] if k and k["id"] == card["id"]), None)
            if now is None:
                break
            ok0 = (self.play("P2").get("replies") or {}).get("Ok", 0)
            n0 = self.reply_count()
            self.click("P2", now["x"], now["y"], wait=0.4)
            self.click("P2", x, y, wait=0.4)
            end = time.monotonic() + 1.5
            while self.reply_count() == n0 and time.monotonic() < end:
                time.sleep(0.2)
            if (self.play("P2").get("replies") or {}).get("Ok", 0) > ok0:
                self.used_spots.add((x, y))
                say(f"      P2 planted card {card['id']} (plant {card['plantType']}) at {(x, y)}")
                time.sleep(0.6)
                if card["plantType"] in INSTANT:   # it goes off at once: no plant stays to look for; the card left both belts
                    for c in COPIES:
                        until(f"card {card['id']} left {c}'s belt", 6, lambda c=c: (None if self.card_on(c, card["id"]) is None else "still there", None))
                    return card["id"], card["plantType"]
                host = self.call("P1", "play").get("plants") or []
                mine = [p for p in host if p.get("owner") == self.friend_id()]
                check(any(p["id"] not in ids0 for p in mine), f"P1 has P2's plant ({[(p['type'], p['row'], p['col']) for p in mine]})")
                check(any(p["type"] == card["plantType"] for p in mine), f"it is the card's plant {card['plantType']}")
                until("same plant on P2", 6, lambda: (None if any(p["type"] == card["plantType"] for p in self.play("P2").get("plants") or []) else "not yet", None))
                return card["id"], card["plantType"]
        raise Failure(f"P2 could not plant card {card} anywhere (replies {self.play('P2').get('replies')})")

    def card_on(self, c, cid):
        return next((k for k in self.call(c, "belt").get("cards") or [] if k and k["id"] == cid), None)

    def holding(self, holder, other, index):
        """holder picks the belt card at index (a full belt, cards at rest); other sees it held and cannot pick it;
        holder puts it down (right click) and other sees it free again."""
        cards = [k for k in self.call(holder, "belt").get("cards") or [] if k]
        card = cards[index]
        self.click(holder, card["x"], card["y"], wait=0.4)
        until(f"{holder} holds card {card['id']}", 3, lambda: (None if (self.card_on(holder, card["id"]) or {}).get("mine") else "not held", None))
        until(f"{other} shows {holder}'s card {card['id']} as held", 3, lambda: (None if (self.card_on(other, card["id"]) or {}).get("held") else str(self.card_on(other, card["id"])), None))
        time.sleep(2.6)   # past the cursor life (2 s): the injected pointer has left the window by now, the hold must stay
        check((self.card_on(other, card["id"]) or {}).get("held"), f"{other} still shows card {card['id']} held after 2.6 s")
        if holder == "P2":
            # The host plants the first card: the belt closes the gap, and the card P2 holds moves along on both screens.
            first = [k for k in self.call("P1", "belt").get("cards") or [] if k][0]
            x0 = self.card_on("P2", card["id"])["x"]
            for x, y in [(play.COL_X(c), yy) for c in (6, 7, 5) for yy in (1.2, -0.2, -1.6)]:
                if (x, y) in self.used_spots:
                    continue
                self.click("P1", first["x"], first["y"], wait=0.4)
                self.click("P1", x, y, wait=0.6)
                if self.card_on("P1", first["id"]) is None:
                    self.used_spots.add((x, y))
                    break
                self.call("P1", "fake-click", x=0.0, y=-4.6, button=1)
                time.sleep(0.4)
            check(self.card_on("P1", first["id"]) is None, f"P1 planted its first card {first['id']}")
            time.sleep(2.0)
            h, g = self.card_on("P1", card["id"]), self.card_on("P2", card["id"])
            check(abs(h["x"] - g["x"]) < 0.05 and g["x"] < x0 - 0.3, f"P2's held card {card['id']} moved with the belt (from {x0} to host {h['x']}, guest {g['x']})")
            check(g.get("mine"), f"P2 still holds card {card['id']}")
            card = g
        o = self.card_on(other, card["id"])
        self.click(other, o["x"], o["y"], wait=0.6)
        now = self.card_on(other, card["id"]) or {}
        check(not now.get("mine"), f"{other} cannot pick up the card {holder} holds ({now})")
        self.call(holder, "fake-click", x=0.0, y=-4.6, button=1)   # right click: put it back
        time.sleep(0.4)
        until(f"{holder} put card {card['id']} down", 3, lambda: (None if not (self.card_on(holder, card["id"]) or {}).get("mine") else "still held", None))
        until(f"{other} shows card {card['id']} free again", 0.8, lambda: (None if not (self.card_on(other, card["id"]) or {}).get("held") else "still held", None))
        self.belts_match(f"after {holder}'s hold")

    def friend_id(self):
        return int(next(k for k in self.deal() if k != "0"))

    def waiting(self):
        return self.call("P1", "waiting")

    def run(self, level, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=level, timeout_s=60)
        self.wait_level("P2 in the level, mirroring", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        until("P1 runs", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))
        self.call("P1", "timescale", value=1.0)

        self.step(3)
        until("three cards on the belt", 40, lambda: (None if len(self.belt("P1")) >= 3 else str(self.belt("P1")), None))
        shared = self.belts_match("start")
        ids = [i for i, _ in shared]
        say(f"      shared belt: {shared}")
        check(len(set(ids)) == len(ids), "no card twice on the belt")
        self.soft("shot", lambda: self.shots("shared"))

        self.step(4)
        used, _ = self.plant_friend_card()
        until("that card left both belts", 6, lambda: (None if all(used not in [i for i, _ in l] for l in (self.belt("P1"), self.belt("P2"), self.deal().get("0") or [])) else f"P1 {self.belt('P1')} P2 {self.belt('P2')}", None))
        self.belts_match("after planting")
        self.soft("shot", lambda: self.shots("planted"))

        self.step(5)
        # The game's own belt decides how many cards it holds (13, ConveyManager.CardUpdate): wait until it stops growing.
        last, still = -1, 0
        end = time.monotonic() + 120
        most = 0
        while time.monotonic() < end and still < 10:
            time.sleep(1.0)
            n = len(self.belt("P1"))
            most = max(most, n)
            still = still + 1 if n == last else 0
            last = n
        check(still >= 10, f"the belt stopped filling ({last} cards)")
        check(most <= 13, f"never more than the game's 13 on the belt ({most})")
        full = self.belts_match("full")
        say(f"      full belt: {len(full)} cards")
        self.soft("shot", lambda: self.shots("full"))
        self.holding("P2", "P1", 2)   # a friend holds a card: the host sees it held and cannot take it
        self.holding("P1", "P2", 4)   # the host holds a card: the friend sees it held and cannot take it

        self.step(6)
        before = sorted(self.belt("P1"))
        # The connection dies with no goodbye (a crash or a lost line): the host waits for the friend. A friend who presses Leave
        # on purpose no longer holds the host (co-op menus goal 11), so the drop is made with drop-link.
        self.call("P2", "drop-link")
        until("P1 waits and pauses", 40, lambda: (lambda w: (None if w["for"] == ["Bob"] and w["timeScale"] == 0 else str(w), w))(self.waiting()))
        time.sleep(3.0)
        check(sorted(self.belt("P1")) == before, "the belt waits for Bob unchanged")
        self.join("P2")
        self.wait_level("P2 mirrors again", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 90)
        until("P1 runs again", 15, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))
        back = sorted(self.belts_match("rejoined"))
        check(all(c in back for c in before), f"Bob sees the same belt again ({before} -> {back})")
        self.soft("shot", lambda: self.shots("rejoined"))
        self.plant_friend_card(cols=(4, 5, 3, 2, 1, 0))   # not onto the first plant: that would fuse

        self.step(7)
        kept = [i for i, _ in self.belt("P1")]
        self.call("P2", "drop-link")   # a lost connection (a deliberate Leave no longer holds the host)
        until("P1 waits again", 40, lambda: (None if self.waiting()["for"] else "not waiting", None))
        self.call("P1", "continue-without")
        until("P1 runs again", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))

        def kept_all():
            have = [i for i, _ in self.belt("P1")]
            return (None if all(i in have for i in kept) else f"had {kept}, now {have}", None)
        until("the host keeps every card on the belt", 15, kept_all)
        self.soft("shot", lambda: self.call("P1", "screenshot", path=os.path.join(self.out, "continued.png")))
        m = self.level("P1").get("mirror") or {}
        check(not m.get("hostMismatches"), f"no sync mismatch ({m.get('hostMismatches')})")

        self.step(8)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--level", type=int, default=27)
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", f"conv{args.level}-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Conveyor(out_dir).run(args.level, args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("CONVEYOR RUN PASSED" if finished and clean else "CONVEYOR RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
