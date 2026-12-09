"""Floating Pot by the player's own flow (plan 2026-12-09-floating-pot, Task 4 step 4). Test copy P1 alone, pool level 21.
Cards are clicked, then the lawn, through the game's mouse code (bot fake-click), not placed by the bot.

  py -I tools/bot/scenarios/floatpot_flow.py [--fp 9126] [--shot PATH.png]

Checks: a Lily Pad card on a bare Flower Pot fuses into a Floating Pot (a Flower Pot card on a Lily Pad in the pool is refused by the game's own rules, printed as INFO); a Lily Pad on a Flower Pot holding a Peashooter does not fuse; a Floating Pot card plants on grass; a Peashooter
is refused on a Floating Pot and no sun is taken; a Cattail goes on it; a Flower Pot dropped on a Lily Pad holding a
Cattail does not fuse; a destroyed Floating Pot on grass takes its Cattail along, on water the Cattail stays. Prints PASS/FAIL per check; exit 1 on a FAIL.
"""
import argparse, os, sys, time
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
os.environ.setdefault("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF42")
os.environ.setdefault("FUSIONMP_OFFSCREEN", "1")
os.environ.setdefault("FUSIONMP_NOPROBE", "1")
import fmp

POT, LILY, PEA, CATTAIL = 27, 12, 0, 252
fails = []


def check(ok, what):
    print(("PASS " if ok else "FAIL ") + what)
    if not ok: fails.append(what)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--fp", type=int, default=9126)
    ap.add_argument("--shot")
    a = ap.parse_args()
    FP = a.fp
    try:
        fmp.launch(["P1"])
        p1 = fmp.Copy("P1")
        fmp.wait_for(p1, lambda s: s.get("scene") == "Main", timeout_s=120, interval_s=2)
        time.sleep(3)
        p1.call("enter-level", type=0, number=21, timeout_s=60)
        time.sleep(6)
        for t in (POT, LILY, PEA, CATTAIL):
            try: p1.call("pick", plant=t, extra=False)
            except Exception as e: print("pick", t, e)
        p1.call("start")
        deadline = time.time() + 30
        while time.time() < deadline and p1.call("level").get("gameStatus") != "InGame": time.sleep(1)
        p1.call("set-sun", sun=2000)
        time.sleep(1)

        def types(r, c): return [p["type"] for p in p1.call("cell", row=r, col=c)["plants"] if p]
        def box(r, c): w = p1.call("box-world", row=r, col=c); return w["x"], w["y"]
        keep = os.environ.get("FP_KEEP_ZOMBIES")
        watched = {}
        def click(x, y, wait=0.8):
            # Zombies of the running level eat test plants during the card waits; clear them unless asked not to.
            if not keep: p1.call("kill-zombies")
            elif types(0, 5) != watched.get("last"):
                watched["last"] = types(0, 5); print("INFO  tile (0,5):", watched["last"], p1.call("cell", row=0, col=5)["plants"], "zombies:", len([o for o in p1.call("positions").get("objects") or [] if "ombie" in str(o)]))
            p1.call("fake-click", x=x, y=y); time.sleep(wait)
        def card(t):
            bank = p1.call("bank")
            k = next((k for k in bank.get("cards") or [] if k and t == (k["plantType"] if k["type"] == 0 and k.get("plantType", 0) > 0 else k["type"])), None)
            return k
        def ready(t, wait_s=40):
            end = time.time() + wait_s
            while time.time() < end:
                k = card(t)
                if k and k.get("cd", 0) >= k.get("fullCd", 0): return k
                if not keep: p1.call("kill-zombies")
                time.sleep(1)
            return card(t)
        def plant_card(t, r, c):
            k = ready(t)
            if not k: return False
            click(k["x"], k["y"]); click(*box(r, c), wait=1.2)
            return True
        def sun(): return p1.call("cell", row=0, col=0)["sun"]
        def packet(t, r, c):
            """Drop a seed packet of type t, then click it where it actually lies (packets drift) and then tile (r, c)."""
            p1.call("drop-card", type=t, x=box(2, 8)[0], y=box(2, 8)[1]); time.sleep(2.0)
            d = next((d for d in p1.call("lawn").get("drops") or [] if d.get("plantType") == t), None)
            if not d: return False
            for _ in range(2):   # a drifting packet can be missed once
                click(d["x"], d["y"], wait=0.8); click(*box(r, c), wait=1.2)
                if t in types(r, c): return True
                d = next((d for d in p1.call("lawn").get("drops") or [] if d.get("plantType") == t), d)
            return False

        # Fusion, both orders: Lily Pad card on a Flower Pot (grass), Flower Pot card on a Lily Pad (water).
        p1.call("plant", type=POT, row=0, col=5)
        check(plant_card(LILY, 0, 5) and types(0, 5) == [FP], f"Lily Pad card on a Flower Pot makes a Floating Pot: {types(0, 5)}")
        p1.call("plant", type=LILY, row=2, col=5)
        plant_card(POT, 2, 5)
        if types(2, 5) != [FP]: k = card(POT); click(k["x"], k["y"])   # refused: put the held card back
        print(f"INFO  Flower Pot card on a Lily Pad in the pool: {types(2, 5)} (the game's own rule decides; pots do not go on water)")

        # The Floating Pot's own card (a dropped packet: the bank holds 4 cards here) planted on grass.
        packet(FP, 1, 7)
        check(types(1, 7) == [FP], f"a Floating Pot packet plants on grass: {types(1, 7)}")
        packet(FP, 3, 3)
        check(types(3, 3) == [FP], f"a Floating Pot packet plants on water: {types(3, 3)}")

        # A Peashooter is refused on a Floating Pot, and no sun is taken.
        if os.environ.get("FP_DEBUG"): print("before Peashooter:", types(0, 5), "zombies:", p1.call("level").get("zombies"))
        s0 = sun()
        k = ready(PEA)
        if k:
            click(k["x"], k["y"]); click(*box(0, 5), wait=1.2)
            check(types(0, 5) == [FP] and sun() >= s0, f"Peashooter refused on a Floating Pot, no sun taken ({s0} -> {sun()}): {types(0, 5)}")
            click(k["x"], k["y"])   # put the held card back
        else:
            check(False, "Peashooter card in the bank")

        # A Cattail goes on it (bank card if picked, else a dropped packet).
        if card(CATTAIL): plant_card(CATTAIL, 0, 5)
        else: packet(CATTAIL, 0, 5)
        check(types(0, 5) == [FP, CATTAIL], f"Cattail planted on a Floating Pot on grass: {types(0, 5)}")
        packet(CATTAIL, 3, 3)
        check(types(3, 3) == [FP, CATTAIL], f"Cattail planted on a Floating Pot on water: {types(3, 3)}")
        k = ready(PEA)
        if k:
            click(k["x"], k["y"]); click(*box(3, 3), wait=1.2)
            check(types(3, 3) == [FP, CATTAIL], f"a second plant is refused: {types(3, 3)}")
            click(k["x"], k["y"])   # put the held card back

        # Review Focus 2: a Lily Pad already holding a Cattail does not fuse with a Flower Pot.
        p1.call("plant", type=LILY, row=3, col=7); p1.call("plant", type=CATTAIL, row=3, col=7)
        plant_card(POT, 3, 7)
        check(FP not in types(3, 7), f"Lily Pad + Cattail and a Flower Pot do not fuse: {types(3, 7)}")
        if POT not in types(3, 7): k = card(POT); click(k["x"], k["y"])   # refused: put the held card back
        # Review 2026-12-09: a Lily Pad card on a Flower Pot that holds a Peashooter must not make a Floating Pot.
        p1.call("plant", type=POT, row=4, col=2); p1.call("plant", type=PEA, row=4, col=2)
        s1 = sun()
        plant_card(LILY, 4, 2)
        check(types(4, 2) == [POT, PEA], f"Lily Pad on a Flower Pot holding a Peashooter does not fuse: {types(4, 2)} (sun {s1} -> {sun()})")
        if LILY not in types(4, 2) and FP not in types(4, 2): k = card(LILY); click(k["x"], k["y"])   # put the held card back
        if a.shot: p1.call("screenshot", path=a.shot)

        # Review Focus 3: a destroyed Floating Pot on grass takes its water plant with it; on water the plant stays.
        # (Destroyed with the bot's hurt to 0 hp: the bot's shovel click misses top plants even for the game's own pot.)
        p1.call("hurt", row=0, col=5, type=FP, hp=0); time.sleep(2)
        check(types(0, 5) == [], f"Floating Pot destroyed on grass: nothing left on the tile: {types(0, 5)}")
        p1.call("hurt", row=3, col=3, type=FP, hp=0); time.sleep(2)
        check(types(3, 3) == [CATTAIL], f"Floating Pot destroyed on water: the Cattail stays on its water: {types(3, 3)}")
    finally:
        fmp.kill()
    print("FLOW " + ("PASSED" if not fails else "FAILED: " + "; ".join(fails)))
    sys.exit(1 if fails else 0)


if __name__ == "__main__":
    main()
