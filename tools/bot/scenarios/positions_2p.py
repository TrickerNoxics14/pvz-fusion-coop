"""Two copies, level N: the host and the friend place stacked plants; then every mirrored object is compared by id."""
import sys, os, time, random, json
from collections import defaultdict
sys.path.insert(0, r"C:\Games\PvZF42\repo\tools\bot\scenarios"); sys.path.insert(0, r"C:\Games\PvZF42\repo\tools\bot")
import conveyor_2p as cv
base, lvl = cv.base, cv.lvl
tag = sys.argv[1]; level = int(sys.argv[2]) if len(sys.argv) > 2 else 36
out = os.path.join(base.ROOT, "scenario-runs", "pos-" + tag)
os.makedirs(out, exist_ok=True)
x = cv.Conveyor(out)
def diff(label):
    time.sleep(1)
    H = x.call("P1", "positions"); F = x.call("P2", "positions")
    h = {o["id"]: o for o in H["objects"] if "x" in o}
    f = {o["id"]: o for o in F["objects"] if "x" in o}
    print("   strays host", [(q["kind"],q["type"],q["row"],q["col"]) for q in H["strays"]][:10], "friend", len(F["strays"]), [(q["kind"],q["type"],q["row"],q["col"],q["x"],q["y"]) for q in F["strays"]][:12], flush=True)
    bh = {k["id"]: k for k in x.call("P1","belt").get("cards") or [] if k}; bf = {k["id"]: k for k in x.call("P2","belt").get("cards") or [] if k}
    bd = [(i, round(bh[i]["x"]-bf[i]["x"],2)) for i in bh if i in bf and abs(bh[i]["x"]-bf[i]["x"])>0.05]
    print("   belt host", len(bh), "friend", len(bf), "x differs", bd[:10], "host only", [i for i in bh if i not in bf][:8], "friend only", [i for i in bf if i not in bh][:8], flush=True)
    worst = defaultdict(lambda: [0, 0.0, 0.0, 0, 0.0, None])   # count, max xy, max z, order mismatches, max scale diff, example
    for i, a in h.items():
        b = f.get(i)
        if b is None or not a["active"]: continue
        k = (a["kind"], a["type"])
        w = worst[k]; w[0] += 1
        dxy = max(abs(a["x"] - b["x"]), abs(a["y"] - b["y"])); dz = abs(a["z"] - b["z"])
        if dxy > w[1]: w[1] = dxy; w[5] = (i, a["row"], a["col"], (a["x"], a["y"], a["z"]), (b["x"], b["y"], b["z"]))
        w[2] = max(w[2], dz)
        if (a["orderLo"], a["orderHi"]) != (b["orderLo"], b["orderHi"]): w[3] += 1
        w[4] = max(w[4], abs(a["sx"] - b["sx"]), abs(a["sy"] - b["sy"]))
    missing = [i for i in h if i not in f and h[i]["active"]]
    print(f"== {tag} {label}: host {len(h)} friend {len(f)} missing on friend {len(missing)}", flush=True)
    for k, w in sorted(worst.items(), key=lambda kv: -kv[1][1]):
        if w[1] > 0.02 or w[2] > 0.02 or w[3] or w[4] > 0.01:
            print(f"   {k}: n={w[0]} maxXY={w[1]:.3f} maxZ={w[2]:.3f} orderDiff={w[3]} scaleDiff={w[4]:.3f} e.g. {w[5]}", flush=True)
    json.dump({"host": list(h.values()), "friend": list(f.values())}, open(os.path.join(out, label + ".json"), "w"))
    for c in ("P1", "P2"): x.call(c, "screenshot", path=os.path.join(out, f"{c}-{label}.png"))
try:
    code, _ = base.run_tool(base.pwsh(base.LAUNCH, "-Copies", "P1,P2"), base.LAUNCH_TIMEOUT_S, "launch", out)
    x.setup()
    x.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD); x.join("P2"); x.wait_session("s", cv.COPIES, 10)
    x.call("P1", "lobby-close"); x.call("P1", "enter-level", type=0, number=level, timeout_s=60)
    x.wait_level("P2 mirroring", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
    time.sleep(4); x.call("P1", "timescale", value=1.0)
    def put(t, r, c):
        try: x.call("P1", "plant", type=t, row=r, col=c)
        except Exception: pass
    for r in (2, 3):
        for c in range(0, 4): put(12, r, c)          # lily pads on water
    for r in range(6):
        for c in range(0, 4): put(23, r, c); put(24, r, c)   # star fruit, then pumpkin over it
    for r in range(6): put(20, r, 4); put(10, r, 5)      # plantern, others
    time.sleep(12)
    diff("belt-full")
    x.call("P2", "leave"); time.sleep(3)
    x.join("P2")
    x.wait_level("P2 mirrors again", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 90)
    diff("late-join")
    time.sleep(15)
    diff("late-join-15s")
finally:
    base.run_tool(base.pwsh(base.LAUNCH, "-Kill"), 120, "kill", out)
