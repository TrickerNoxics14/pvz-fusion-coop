"""Milestone 3b scenario (plan Task 6): the friend (P2) plants, is refused for the right reasons and shovels, through its own
game's click path (injected clicks into the copy's own Input; the owner's mouse is not used). The host (P1) does the work.
Synchronized screenshots at each step; checks on both copies.

  py -I tools/bot/scenarios/play_2p.py [--allow-others] [--out-dir DIR]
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
import mirror_2p as mir  # noqa: E402

lvl, base = mir.lvl, mir.base
COPIES = mir.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure

STEPS = {
    1: "snapshot the owner save, launch P1 and P2, names, lobbies",
    2: "P1 hosts, P2 joins; level 2; P1 picks Sunflower, P2 picks Peashooter and its next plant; start",
    3: "P2 plays: friend play on, its own packets in its bank, the host has its packets",
    4: "P2 plants a Peashooter at row 2 col 1: on P1's lawn with owner P2, sun down by its cost, P2's packet cools",
    5: "P2 clicks its recharging Peashooter and a cell: its game does not pick it up, no request, nothing planted",
    6: "after the cooldown, P2 plants a Peashooter on its Peashooter: the game's recipe fuses them (owner P2); then once more: Occupied unless that fuses too",
    7: "P2 picks the card, the host's sun drops to 50, P2 clicks the cell: NoSun",
    8: "P2 shovels its plant: gone on both",
    9: "race: requests held, P2 aims at row 3 col 3, P1 plants a Sunflower there itself; released: one plant (fused per the recipes, or the host's with P2 Occupied)",
    10: "checks: no create the friend's game made by itself, the owner save unchanged; back to the menu",
}
base.STEPS = STEPS
PEASHOOTER, SUNFLOWER, WALLNUT, PUMPKIN, SUPER_MACHINE_NUT = 0, 1, 3, 24, 1151
COL_X = lambda c: -4.88 + 1.355 * c      # columns at -4.88, -3.53, -2.17 (probe 3b)
ROW_Y = lambda r: 2.40 - 1.67 * r         # rows at 2.40, 0.73, -0.94 ...


class Play(mir.Scenario):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def call(self, c, cmd, **kw):
        return self.bots[c].call(cmd, **kw)

    def play(self, c):
        return self.call(c, "play")

    def dump(self, label):
        data = {"label": label}
        for c in COPIES:
            for what in ("play", "bank"):
                try:
                    data[c + "." + what] = self.call(c, what, timeout_s=20)
                except Exception as e:  # noqa: BLE001
                    data[c + "." + what] = {"error": str(e)}
        with open(os.path.join(self.out, f"rec-{label}.json"), "w", encoding="utf-8") as f:
            json.dump(data, f, indent=1, default=str)
        return data

    def click(self, c, x, y, wait=0.5):
        self.call(c, "fake-click", x=x, y=y)
        time.sleep(wait)

    def card(self, c, plant_type):
        bank = self.call(c, "bank")
        card = next((k for k in bank.get("cards") or [] if k and plant_type == (k["plantType"] if k["type"] == 0 and k.get("plantType", 0) > 0 else k["type"])), None)
        if card is None:
            raise Failure(f"{c} has no card {plant_type} in its bank: {[k and k['type'] for k in bank.get('cards') or []]}")
        return card

    def fuses(self, a, b):
        """The game's recipe result for a plant of type a with type b placed on it (either order), or None."""
        rec = self.call("P1", "recipes", types=f"{a},{b}").get("recipes") or []
        hit = next((r for r in rec if {r["a"], r["b"]} == {a, b} and r["any"]), None)
        return hit["c"] if hit else None

    def reply_count(self, c=None):
        return sum((self.play("P2").get("replies") or {}).values())

    def friend_plants(self, cell_type, row, col):
        return [p for p in self.play("P1").get("plants") or [] if p["row"] == row and p["col"] == col and (cell_type is None or p["type"] == cell_type)]

    def request(self, plant_type, row, col, expect, timeout_s=10, before_cell=None):
        """P2 picks the card and clicks the cell; waits for the host's reply and checks its reason."""
        before = self.play("P2")
        n0 = sum((before.get("replies") or {}).values())
        r0 = (before.get("replies") or {}).get(expect, 0)
        k = self.card("P2", plant_type)
        self.click("P2", k["x"], k["y"], wait=0.6)
        if before_cell:
            before_cell()
            time.sleep(0.3)
        self.click("P2", COL_X(col), ROW_Y(row), wait=0.3)

        def probe():
            p = self.play("P2")
            n = sum((p.get("replies") or {}).values())
            return (None if n > n0 else f"{n - n0} new replies", p)
        p, s = until(f"P2's reply to planting {plant_type} at {row},{col}", timeout_s, probe)
        got = {k2: v - (before.get("replies") or {}).get(k2, 0) for k2, v in (p.get("replies") or {}).items() if v != (before.get("replies") or {}).get(k2, 0)}
        check((p.get("replies") or {}).get(expect, 0) == r0 + 1, f"the host answered {expect} (got {got}, text \"{p.get('lastText')}\", {s:.2f} s)")
        return p

    def run(self, min_free_gb, allow_others=False):
        say(); say(f"--- step 1: {STEPS[1]}")
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        p2 = self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        lib2 = [int(x) for x in p2.get("library") or []]
        say(f"      P1 pick Sunflower: {self.call('P1', 'pick', plant=SUNFLOWER, extra=False)}")
        check(PEASHOOTER in lib2, "Peashooter is in P2's library")
        say(f"      P2 pick Peashooter: {self.call('P2', 'pick', plant=PEASHOOTER, extra=False)}")
        # A Wall-nut when the library has one: 3b refused Wall-nuts everywhere (research m3d); a plain one must plant.
        self.second = WALLNUT if WALLNUT in lib2 else next((x for x in lib2 if x not in (PEASHOOTER, SUNFLOWER)), None)
        if self.second is not None:
            say(f"      P2 pick {self.second}: {self.call('P2', 'pick', plant=self.second, extra=False)}")
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 5)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 20)

        self.step(3)
        p, _ = until("P2's friend play on", 10, lambda: (None if self.play("P2").get("friendActive") else "off", self.play("P2")))
        check(p.get("friendHooksOk") is True, "every friend-play hook attached on P2")
        banks = self.play("P1").get("banks") or {}
        say(f"      host's packets for P2: {banks}")
        check("1" in banks and any(k["type"] == PEASHOOTER for k in banks["1"]), "the host has P2's Peashooter packet")
        cards2 = [k["type"] for k in self.call("P2", "bank").get("cards") or [] if k]
        check(PEASHOOTER in cards2, f"P2's own bank shows its Peashooter (cards {cards2})")
        self.dump("start")
        self.soft("shots", lambda: self.shots("start"))

        self.step(4)
        sun0 = self.call("P1", "bank").get("sun")
        cost = next(k["cost"] for k in banks["1"] if k["type"] == PEASHOOTER)
        self.request(PEASHOOTER, 2, 1, "Ok")
        plants = self.friend_plants(PEASHOOTER, 2, 1)
        check(len(plants) == 1 and plants[0]["owner"] == 1, f"P1's lawn has the Peashooter at 2,1 with owner P2 ({plants})")
        sun1 = self.call("P1", "bank").get("sun")
        check(sun1 in (sun0 - cost, sun0 - cost + 25), f"the host's sun went {sun0} -> {sun1} (cost {cost}; a sky sun may land)")
        _, s = until("P2's lawn shows the plant", 5, lambda: (None if any(q["row"] == 2 and q["col"] == 1 for q in self.play("P2").get("plants") or []) else "not yet", None))
        k = self.card("P2", PEASHOOTER)
        check(k["cd"] < k["fullCd"], f"P2's Peashooter card cools down from the host's packet ({k['cd']}/{k['fullCd']})")
        self.dump("planted")
        self.soft("shots", lambda: self.shots("planted"))

        self.step(5)
        # Run 2: the friend's own game does not pick up a recharging card (ClickCard false), so nothing is asked; the
        # host's Cooling answer is for races only (unit tests).
        sent0 = self.play("P2").get("requestsSent", 0)
        k = self.card("P2", PEASHOOTER)
        self.click("P2", k["x"], k["y"], wait=0.6)
        self.click("P2", COL_X(2), ROW_Y(2), wait=0.8)
        check(self.play("P2").get("requestsSent", 0) == sent0, "no request for a recharging card")
        check(not self.friend_plants(None, 2, 2), "nothing planted at 2,2")
        self.soft("shots", lambda: self.shots("cooling"))

        self.step(6)
        ready = lambda: until("P2's Peashooter ready again", 15, lambda: (None if (lambda k: k["cd"] >= k["fullCd"])(self.card("P2", PEASHOOTER)) else "cooling", None))
        ready()
        fused = self.fuses(PEASHOOTER, PEASHOOTER)
        check(fused is not None, f"the game's recipes fuse Peashooter with Peashooter (got {fused})")
        self.request(PEASHOOTER, 2, 1, "Ok")
        at = until("the fused plant at 2,1 on P1", 5, lambda: (None if [q for q in self.friend_plants(None, 2, 1) if q["type"] == fused] else f"cell {self.friend_plants(None, 2, 1)}", self.friend_plants(None, 2, 1)))[0]
        check(len(at) == 1 and at[0]["type"] == fused and at[0]["owner"] == 1, f"one plant at 2,1, the fused {fused}, owner P2 ({at})")
        until("the fused plant on P2's lawn", 5, lambda: (None if any(q["row"] == 2 and q["col"] == 1 and q["type"] == fused for q in self.play("P2").get("plants") or []) else "not yet", None))
        self.soft("shots", lambda: self.shots("fused"))
        ready()
        again = self.fuses(fused, PEASHOOTER)
        self.request(PEASHOOTER, 2, 1, "Occupied" if again is None else "Ok")
        check(len(self.friend_plants(None, 2, 1)) == 1, f"still one plant at 2,1 ({self.friend_plants(None, 2, 1)})")
        self.soft("shots", lambda: self.shots("occupied"))

        self.step(7)
        # The friend picks the card while the sun is enough; the host's sun drops before the lawn click (a teammate
        # spent it): the host answers NoSun and the card goes back. (Fusion run 1: wait for the recharge first.)
        ready()
        self.request(PEASHOOTER, 4, 4, "NoSun", before_cell=lambda: self.call("P1", "set-sun", sun=50))
        check(not self.friend_plants(None, 4, 4), "nothing planted at 4,4")
        self.soft("shots", lambda: self.shots("nosun"))
        self.call("P1", "set-sun", sun=500)

        self.step(8)
        plant = self.friend_plants(None, 2, 1)[0]
        n0 = self.reply_count()
        b2 = self.call("P2", "bank")
        self.click("P2", b2["shovelX"], b2["shovelY"], wait=0.6)
        self.click("P2", COL_X(1), ROW_Y(2), wait=0.3)
        p, _ = until("P2's shovel reply", 10, lambda: (None if self.reply_count() > n0 else "none", self.play("P2")))
        check((p.get("replies") or {}).get("Ok", 0) >= 2, f"the host accepted the shovel ({p.get('replies')})")
        until("the Peashooter gone on P1", 5, lambda: (None if not self.friend_plants(None, 2, 1) else "still there", None))
        until("the Peashooter gone on P2", 5, lambda: (None if not any(q["row"] == 2 and q["col"] == 1 for q in self.play("P2").get("plants") or []) else "still there", None))
        say(f"      plant {plant['id']} shovelled")
        if self.second == WALLNUT:
            self.request(WALLNUT, 1, 4, "Ok")
            check(any(q["type"] == WALLNUT and q["owner"] == 1 for q in self.friend_plants(None, 1, 4)), f"P2's plain Wall-nut is at 1,4 ({self.friend_plants(None, 1, 4)})")
            # 3d item 1: a Wall-nut on a Super Machine Nut upgrades it (probe 3d: the game's Summon; no new plant).
            say(f"      host test plant: {self.call('P1', 'plant', type=SUPER_MACHINE_NUT, row=0, col=6, free=1)}")
            until("P2's Wall-nut ready again", 20, lambda: (None if (lambda k: k["cd"] >= k["fullCd"])(self.card("P2", WALLNUT)) else "cooling", None))
            hp0 = (self.call("P1", "cell", row=0, col=6).get("plants") or [{}])[0].get("hp")
            sun0 = self.call("P1", "bank").get("sun")
            self.request(WALLNUT, 0, 6, "Ok")
            c = self.call("P1", "cell", row=0, col=6)
            types = [q["type"] for q in c.get("plants") or [] if q]
            check(types == [SUPER_MACHINE_NUT], f"no new plant on the Super Machine Nut ({types})")
            hp1 = (c.get('plants') or [{}])[0].get('hp')
            check(hp1 is not None and hp0 is not None and hp1 > hp0, f"the Super Machine Nut was healed as by the host's own click ({hp0} -> {hp1}); host sun {sun0} -> {c.get('sun')}")
            self.soft("shots", lambda: self.shots("machine-nut"))
        if self.second == WALLNUT:
            # 3e glove: the friend moves its Wall-nut (request sent directly; the click harness cannot drive the pick).
            at = lambda c, r, col: [q for q in self.play(c).get("plants") or [] if q["row"] == r and q["col"] == col]
            nut = at("P2", 1, 4)[0]
            n0 = self.reply_count()
            check(self.call("P2", "play-move", id=nut["id"], row=1, col=5).get("sent") is True, "P2 sent the glove request")
            until("P2's glove reply", 10, lambda: (None if self.reply_count() > n0 else "none", None))
            until("the Wall-nut at 1,5 on both", 5, lambda: (None if at("P1", 1, 5) and at("P2", 1, 5) and not at("P2", 1, 4) else f"P1 {at('P1', 1, 5)} P2 {at('P2', 1, 5)}", None))
            check(at("P1", 1, 5)[0]["owner"] == 1, "the moved Wall-nut is still P2's")
            self.soft("shots", lambda: self.shots("glove-moved"))
            moved = at("P2", 1, 5)[0]
            n0 = self.reply_count()
            before = (self.play("P2").get("replies") or {}).get("Cooling", 0)
            self.call("P2", "play-move", id=moved["id"], row=1, col=6)
            until("P2's second glove reply", 10, lambda: (None if self.reply_count() > n0 else "none", None))
            p = self.play("P2")
            check((p.get("replies") or {}).get("Cooling", 0) == before + 1, f"the glove is recharging ({p.get('replies')}, \"{p.get('lastText')}\")")
            check(len(at("P1", 1, 5)) == 1 and not at("P1", 1, 6), "the plant did not move again")
        # 3d item 2: on a stacked cell the friend's shovel takes the top plant, as the game's shovel does.
        say(f"      host stacks: {self.call('P1', 'plant', type=PEASHOOTER, row=4, col=7, free=1)} {self.call('P1', 'plant', type=PUMPKIN, row=4, col=7, free=1)}")
        time.sleep(0.5)
        n0 = self.reply_count()
        b2 = self.call("P2", "bank")
        self.click("P2", b2["shovelX"], b2["shovelY"], wait=0.6)
        self.click("P2", COL_X(7), ROW_Y(4), wait=0.3)
        until("P2's stacked-shovel reply", 10, lambda: (None if self.reply_count() > n0 else "none", None))
        time.sleep(0.5)
        types = [q["type"] for q in self.call("P1", "cell", row=4, col=7).get("plants") or [] if q]
        check(types == [PEASHOOTER], f"the Pumpkin went, the Peashooter stayed ({types})")
        self.soft("shots", lambda: self.shots("stacked-shovel"))
        self.soft("shots", lambda: self.shots("shovelled"))

        self.step(9)
        until("P2's Peashooter ready again", 15, lambda: (None if (lambda k: k["cd"] >= k["fullCd"])(self.card("P2", PEASHOOTER)) else "cooling", None))
        self.call("P1", "play-hold", on=1)
        n0 = self.reply_count()
        k = self.card("P2", PEASHOOTER)
        self.click("P2", k["x"], k["y"], wait=0.6)
        self.click("P2", COL_X(3), ROW_Y(3), wait=0.3)
        until("the request waits on the host", 5, lambda: (None if self.play("P1").get("heldMax", 0) >= 1 else "not held yet", None))
        k1 = self.card("P1", SUNFLOWER)
        self.click("P1", k1["x"], k1["y"], wait=0.6)
        self.click("P1", COL_X(3), ROW_Y(3), wait=0.6)
        check(len(self.friend_plants(SUNFLOWER, 3, 3)) == 1, "P1's own Sunflower is at 3,3")
        before = dict(self.play("P2").get("replies") or {})
        self.call("P1", "play-hold", on=0)
        p, _ = until("P2's reply after the release", 10, lambda: (None if self.reply_count() > n0 else "none", self.play("P2")))
        race_fuse = self.fuses(SUNFLOWER, PEASHOOTER)
        time.sleep(0.5)
        at = self.friend_plants(None, 3, 3)
        new = {k2: v - before.get(k2, 0) for k2, v in (p.get("replies") or {}).items() if v != before.get(k2, 0)}
        if race_fuse is None:
            check(new == {"Occupied": 1}, f"P2 got Occupied ({new})")
            check(len(at) == 1 and at[0]["type"] == SUNFLOWER and at[0]["owner"] == 0, f"exactly one plant at 3,3, the host's ({at})")
        else:
            check(new == {"Ok": 1}, f"P2's Peashooter fused onto the host's Sunflower ({new})")
            check(len(at) == 1 and at[0]["type"] == race_fuse, f"exactly one plant at 3,3, the fused {race_fuse} ({at})")
        self.soft("shots", lambda: self.shots("race"))

        self.step(10)
        lawn2 = self.call("P2", "lawn")
        check(lawn2.get("createsSkipped", 0) == 0, f"P2's game made nothing by itself (createsSkipped {lawn2.get('createsSkipped')})")
        p2 = self.play("P2")
        say(f"      P2: sent {p2.get('requestsSent')}, replies {p2.get('replies')}, refused here {p2.get('refusedHere')}")
        say(f"      host handled: {self.play('P1').get('handled')}")
        self.dump("end")
        self.soft("to menu", self.to_menu_both)
        self.assert_isolated(COPIES)
        self.mark("play 2p finished")
        time.sleep(0.5)

    def soft(self, what, fn):
        try:
            return fn()
        except Exception as e:  # noqa: BLE001
            say(f"      ({what} failed, recorded) {e}")
            return None


def main(argv=None):
    ap = argparse.ArgumentParser(description="Milestone 3b play-together run (2 real copies).")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "play2p-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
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
            Play(out_dir).run(args.min_free_gb, args.allow_others)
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
        say("PLAY RUN PASSED" if finished and clean else "PLAY RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
