"""Floating Pot probe (plan docs/superpowers/plans/2026-12-09-floating-pot.md, Tasks 1, 3 and 4). Test copy P1 alone.

Records, in a pool level and a roof level, the game's own placement answer (bot `can-plant` = CreatePlant.CheckBox)
for a set of plant types on a set of tiles, plus plant facts. Nothing is placed by `can-plant`; tiles with a pot or a
lily are made first with the bot's `plant` (free).

  py -I tools/bot/scenarios/floatpot_probe.py OUT.json [--fp ID]

With --fp ID (the Floating Pot's PlantType, Tasks 3/4) the matrix also gets tiles holding a Floating Pot, and the
Floating Pot as a candidate, and the recipe check.
"""
import argparse, json, os, sys, time
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
os.environ.setdefault("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF42")
os.environ.setdefault("FUSIONMP_OFFSCREEN", "1")
os.environ.setdefault("FUSIONMP_NOPROBE", "1")
import fmp

POT, LILY, PEA, SEASHROOM, KELP, CATTAIL = 27, 12, 0, 19, 15, 252
POOL_LEVEL, ROOF_LEVEL = 21, 41


def run_level(p1, number, tiles, setups, candidates, fp):
    p1.call("enter-level", type=0, number=number, timeout_s=60)
    time.sleep(6)
    for t in (POT, LILY):
        try: p1.call("pick", plant=t, extra=False)
        except Exception: pass
    p1.call("start")
    deadline = time.time() + 30
    while time.time() < deadline and p1.call("level").get("gameStatus") != "InGame": time.sleep(1)
    info = p1.call("level")
    p1.call("set-sun", sun=9000)
    for name, (row, col, layers) in setups.items():
        for t in layers:
            p1.call("plant", type=t, row=row, col=col)
        tiles[name] = (row, col)
    shot = os.environ.get("FP_SHOT")
    if shot:
        p1.call("screenshot", path=shot.replace(".png", f"-{number}.png"))
    out = {"scene": info.get("sceneType"), "status": info.get("gameStatus"), "matrix": {}}
    for name, (row, col) in tiles.items():
        out["matrix"][name] = {str(c): p1.call("can-plant", type=c, row=row, col=col)["ok"] for c in candidates}
    out["cells"] = {name: p1.call("cell", row=r, col=c) for name, (r, c) in tiles.items()}
    p1.call("to-menu")
    time.sleep(4)
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("out")
    ap.add_argument("--fp", type=int)
    a = ap.parse_args()
    fp = a.fp
    cands = [POT, LILY, PEA, SEASHROOM, KELP, CATTAIL] + ([fp] if fp else [])
    res = {}
    try:
        fmp.launch(["P1"])
        p1 = fmp.Copy("P1")
        fmp.wait_for(p1, lambda s: s.get("scene") == "Main", timeout_s=120, interval_s=2)
        time.sleep(3)
        res["kinds"] = p1.call("plant-kinds")
        res["info"] = {str(t): p1.call("plant-info", type=t) for t in [POT, LILY, CATTAIL, SEASHROOM, KELP, 1460] + ([fp] if fp else [])}
        res["seapot_from"] = p1.call("mixes-to", result=1460)
        res["recipes"] = p1.call("recipes", types=",".join(str(x) for x in [POT, LILY] + ([fp] if fp else [])))
        pool_setups = {"grass+pot": (1, 4, [POT]), "water+lily": (3, 4, [LILY]), "water+lily+cattail": (2, 6, [LILY, CATTAIL])}
        roof_setups = {"roof+pot": (2, 7, [POT])}
        if fp:
            pool_setups.update({"grass+fp": (0, 6, [fp]), "water+fp": (3, 6, [fp]), "grass+fp+cattail": (4, 6, [fp, CATTAIL])})
            roof_setups.update({"roof+fp": (3, 7, [fp])})
        res["pool"] = run_level(p1, POOL_LEVEL, {"grass": (0, 2), "water": (2, 2)}, pool_setups, cands, fp)
        res["roof"] = run_level(p1, ROOF_LEVEL, {"roof": (1, 7)}, roof_setups, cands, fp)
    finally:
        json.dump(res, open(a.out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
        fmp.kill()
    for lvl in ("pool", "roof"):
        if lvl in res:
            print(lvl, res[lvl]["scene"], res[lvl]["status"])
            for tile, row in res[lvl]["matrix"].items(): print("  ", tile.ljust(20), row)


if __name__ == "__main__":
    main()
