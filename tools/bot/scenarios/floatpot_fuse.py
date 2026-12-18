"""Floating Pot: a water plant in it fuses on grass too (owner 2026-12-11: "I can plant water plants, but I can't fuse them";
the game said "This cannot be fused on land."). Test copy P1 alone, pool level 21, grass tile (0, 5). The fusion is made
the player's way: a seed packet of the second plant is clicked, then the tile.

  py -I tools/bot/scenarios/floatpot_fuse.py [--fp 9126]
"""
import argparse, os, sys, time
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
os.environ.setdefault("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF42")
os.environ.setdefault("FUSIONMP_NOPROBE", "1")
import fmp

CATTAIL = 252
WATER_RESULTS = [314, 926, 958, 993, 1068, 1069, 1478]   # Cattail fusions that stay water plants
fails = []


def check(ok, what):
    print(("PASS " if ok else "FAIL ") + what)
    if not ok: fails.append(what)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--fp", type=int, default=9126)
    a = ap.parse_args()
    FP = a.fp
    try:
        fmp.launch(["P1"])
        p1 = fmp.Copy("P1")
        fmp.wait_for(p1, lambda s: s.get("scene") == "Main", timeout_s=120, interval_s=2)
        time.sleep(3)
        recipes = []
        for r in WATER_RESULTS:
            for m in p1.call("mixes-to", result=r).get("mixes") or []:
                x, y = m.get("a"), m.get("b")
                if CATTAIL in (x, y): recipes.append((r, y if x == CATTAIL else x))
        print("INFO  Cattail fusions into water plants (result, second plant):", recipes)
        check(bool(recipes), "a recipe fuses a Cattail into another water plant")
        if not recipes: return
        p1.call("enter-level", type=0, number=21, timeout_s=60)
        time.sleep(6)
        try: p1.call("pick", plant=0, extra=False)
        except Exception as e: print("pick", e)
        p1.call("start")
        deadline = time.time() + 30
        while time.time() < deadline and p1.call("level").get("gameStatus") != "InGame": time.sleep(1)
        p1.call("set-sun", sun=9999)
        time.sleep(1)

        def types(r, c): return [p["type"] for p in p1.call("cell", row=r, col=c)["plants"] if p]
        def box(r, c): w = p1.call("box-world", row=r, col=c); return w["x"], w["y"]
        def click(x, y, wait=0.8):
            p1.call("kill-zombies"); p1.call("fake-click", x=x, y=y); time.sleep(wait)
        def packet(t, r, c):
            p1.call("drop-card", type=t, x=box(2, 8)[0], y=box(2, 8)[1]); time.sleep(2.0)
            d = next((d for d in p1.call("lawn").get("drops") or [] if d.get("plantType") == t), None)
            if not d: return False
            click(d["x"], d["y"], wait=0.8); click(*box(r, c), wait=1.5)
            return True

        p1.call("plant", type=FP, row=0, col=5); time.sleep(0.5)
        p1.call("plant", type=CATTAIL, row=0, col=5); time.sleep(0.5)
        check(sorted(types(0, 5)) == sorted([FP, CATTAIL]), f"a Cattail in a Floating Pot on grass: {types(0, 5)}")
        for result, second in recipes[:2]:
            packet(second, 0, 5)
            got = types(0, 5)
            check(result in got and FP in got, f"Cattail + {second} fuses into {result} on the Floating Pot: {got}")
            if result in got:
                break
        p1.call("screenshot", path=os.path.join(os.environ.get("TEMP", "."), "floatpot_fuse.png"))
    finally:
        fmp.kill()
    print("FUSE " + ("PASSED" if not fails else "FAILED: " + "; ".join(fails)))
    sys.exit(1 if fails else 0)


if __name__ == "__main__":
    main()
