"""Special belt cards together (Element conveyor level 1-168, 2026-12-10). The game's belt sometimes makes a special card
(Chaos, Upgrade, Defence, Buff: ConveyManager.ElementCardEffect) instead of a plant card. This checks that both belts list
it (same number, same kind, same x), that P2 can use it with its own click (a request to the host; the effect happens once, on
the host, and reaches both screens), that the card then leaves both belts, and that the host's own click on one still works
as the game's own. NOT RUN YET (written 2026-12-10, nothing was launched).

  py -I tools/bot/scenarios/special_belt_2p.py [--level N] [--allow-others] [--min-free-gb N] [--rounds N]

A special card comes about one card in ten once ten cards have been made. The scenario waits for a natural one for 30 s; when
none comes it asks the host copy for one through the game's own ElementCardEffect (bot command belt special=1; the kind is
the game's random choice). Rounds alternate P2, P1, P2 ... until P2 and P1 have each used one and an effect that can be seen
was seen (Chaos: a plant card changed its plant; Defence: a card lay down on the lawn), at most --rounds rounds.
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
import conveyor_2p as conv  # noqa: E402

play = conv.play
mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
KINDS = {10: "ElementChaosCard", 11: "ElementUpgradeCard", 12: "ElementDefenceCard", 13: "ElementBuffCard"}
base.STEPS = {1: "launch", 2: "Element conveyor level together", 3: "a special card on both belts", 4: "special cards used",
              5: "leave"}


class SpecialBelt(conv.Conveyor):
    def specials(self, c):
        return [x for x in self.call(c, "belt").get("cards") or [] if x and x.get("special")]

    def plants_of(self, c):
        return {x["id"]: x["plantType"] for x in self.call(c, "belt").get("cards") or [] if x and not x.get("special")}

    def loose_drops(self, c):
        return len([d for d in self.call(c, "lawn").get("drops") or [] if d.get("parent") != "Content"])

    def ok_replies(self):
        return (self.play("P2").get("replies") or {}).get("Ok", 0)

    def special_on(self, c, cid):
        return next((x for x in self.specials(c) if x["id"] == cid), None)

    def get_special(self):
        """The host's special card: a natural one if it comes within 30 s, else one made by the game's own method."""
        end = time.monotonic() + 30
        while time.monotonic() < end:
            known = self.specials("P1")
            if known:
                say(f"      a special card came by itself: {known[0]['kindName']} (id {known[0]['id']})")
                return known[0]
            time.sleep(1.0)
        # The game deals a special only into a free place: a full belt (13) has none, and a forced card would wait beyond
        # the belt's edge. The host plants cards first, as a player would, until there is room.
        spots = [(play.COL_X(c), y) for c in range(8, -1, -1) for y in (2.6, 1.2, -0.2, -1.6, -3.0)]
        while len([k for k in self.call("P1", "belt").get("cards") or [] if k and not k.get("special")]) >= 11 and spots:
            first = next(k for k in self.call("P1", "belt").get("cards") or [] if k and not k.get("special"))
            x, y = spots.pop(0)
            self.click("P1", first["x"], first["y"], wait=0.4)
            self.click("P1", x, y, wait=0.6)
            if self.special_on("P1", 0) is None and any(k and k["id"] == first["id"] for k in self.call("P1", "belt").get("cards") or []):
                self.call("P1", "fake-click", x=0.0, y=-4.6, button=1)   # not planted there: put it back, try the next spot
                time.sleep(0.4)
        time.sleep(3.0)   # the belt closes the gaps
        say("      no special card came by itself in 30 s: asking the host for one (game's ElementCardEffect)")
        r = self.call("P1", "belt", special=1)
        check(r.get("madeSpecial") == 1, f"the game made a special card ({r.get('madeSpecial')})")
        known, _ = until("the host lists its special card", 10, lambda: (lambda k: (None if k else "none yet", k))(self.specials("P1")))
        return known[0]

    def round(self, user, n):
        say(f"      round {n}: {user} uses the special card")
        sp = self.get_special()
        cid, kind = sp["id"], sp["kind"]
        check(cid > 0 and kind in KINDS, f"the card has a belt number and a known kind ({cid}, {kind})")
        # Both belts list it, with the same number and kind, and it stands at the same x once it has come to rest.
        def both():
            h, g = self.special_on("P1", cid), self.special_on("P2", cid)
            if h is None or g is None:
                return (f"host {h and h['x']}, friend {g and g['x']}", None)
            return (None if g["kind"] == h["kind"] and abs(h["x"] - g["x"]) < 0.05 else f"host x {h['x']} kind {h['kind']}, friend x {g['x']} kind {g['kind']}", (h, g))
        (h, g), secs = until(f"special {cid}: both belts list it at the same x", 40, both)
        say(f"      both belts show {h['kindName']} {cid} at x {h['x']} after {secs:.1f} s (scale host {h['scale']}, friend {g['scale']})")
        check(abs(h["scale"] - g["scale"]) < 0.02 and abs(h["y"] - g["y"]) < 0.05, f"same look: y {h['y']}/{g['y']}, scale {h['scale']}/{g['scale']}")
        # A card slides in from beyond the belt's edge, where a click cannot reach it (the game's own UI hit test is masked):
        # click it only once it has stopped, as a player would.
        def rest():
            a = self.special_on("P2", cid); time.sleep(0.5); b = self.special_on("P2", cid)
            return (None if a and b and abs(a["x"] - b["x"]) < 0.01 else f"moving {a and a['x']} -> {b and b['x']}", b)
        g, secs = until(f"special {cid} came to rest", 30, rest)
        # The friend's belt is 0.1 s behind the host's: the belt may move on (a gap closing) right after the friend's card was
        # seen still, so both are compared until they agree.
        def same():
            h, g2 = self.special_on("P1", cid), self.special_on("P2", cid)
            ok = h is not None and g2 is not None and abs(h["x"] - g2["x"]) < 0.05
            return (None if ok else f"host {h and h['x']}, friend {g2 and g2['x']}", (h, g2))
        (h, g), _ = until(f"special {cid} at rest at the same x on both", 3, same)
        self.soft("shot", lambda: self.shots(f"special{n}-before"))
        # Baselines for the effect.
        types0, loose0, ok0 = self.plants_of("P1"), self.loose_drops("P1"), self.ok_replies()
        self.click(user, g["x"] if user == "P2" else h["x"], g["y"] if user == "P2" else h["y"], wait=0.5)
        if user == "P2":
            until("the host's OK reply reached P2", 8, lambda: (None if self.ok_replies() > ok0 else f"replies {self.play('P2').get('replies')}", None))
        for c in COPIES:
            until(f"special {cid} left {c}'s belt", 8, lambda c=c: (None if self.special_on(c, cid) is None else "still there", None))
        self.soft("shot", lambda: self.shots(f"special{n}-after"))
        seen = None
        if kind == 12:   # Defence: the game lays a card down on the lawn
            until("Defence: a card lies on the host's lawn", 8, lambda: (None if self.loose_drops("P1") > loose0 else "no new card", None))
            seen = "a card was laid down on the lawn"
        elif kind == 10:   # Chaos: the plant cards on the belt are changed at random
            types1 = self.plants_of("P1")
            changed = [i for i in types0 if i in types1 and types0[i] != types1[i]]
            check(changed or len(types0) < 2, f"Chaos changed the plant of a card on the host's belt ({types0} -> {types1})")
            seen = f"{len(changed)} card(s) changed plant"
        elif kind == 11:   # Upgrade: only cards with an upgrade change; either way both belts must agree
            types1 = self.plants_of("P1")
            seen = f"{len([i for i in types0 if i in types1 and types0[i] != types1[i]])} card(s) upgraded"
        else:   # Buff: a random travel buff is unlocked; nothing on the belt shows it
            seen = None
        say(f"      {KINDS[kind]} used by {user}: {seen or 'no effect on the belt to see'}")
        # Plants changed by Chaos or Upgrade are the same plants on both belts (the pool and the friend's view too).
        self.belts_match(f"after special {cid}")
        m = self.level("P1").get("mirror") or {}
        check(not m.get("hostMismatches"), f"no sync mismatch ({m.get('hostMismatches')})")
        return kind, seen is not None and kind in (10, 12)

    def run(self, level, min_free_gb, allow_others, rounds):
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
        self.call("P1", "enter-level", type=1, number=level, timeout_s=60)
        self.wait_level("P2 in the level, mirroring", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        until("P1 runs", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.waiting()))
        self.call("P1", "timescale", value=1.0)

        self.step(3)
        until("three cards on the belt", 40, lambda: (None if len(self.belt("P1")) >= 3 else str(self.belt("P1")), None))
        self.belts_match("start")

        self.step(4)
        used, probed = set(), False
        for n in range(1, rounds + 1):
            user = "P2" if n % 2 == 1 else "P1"
            kind, saw = self.round(user, n)
            used.add(user)
            probed = probed or (saw and user == "P2")
            if used == {"P1", "P2"} and probed:
                break
        check(used == {"P1", "P2"}, f"both players used a special card (P2 and P1; used by {sorted(used)})")
        check(probed, f"a special card whose effect can be seen (Chaos or Defence) was used by P2 in {rounds} rounds")

        self.step(5)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--level", type=int, default=168)
    ap.add_argument("--rounds", type=int, default=8)
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", f"special{args.level}-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            SpecialBelt(out_dir).run(args.level, args.min_free_gb, args.allow_others, args.rounds)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SPECIAL BELT RUN PASSED" if finished and clean else "SPECIAL BELT RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
