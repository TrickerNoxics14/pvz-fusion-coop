"""Floating Pot in co-op (plan 2026-12-09-floating-pot, Task 5). Test copies P1 (host) and P2 (friend).

Part 1: FloatingPot.dll on P1 only -> P2's join is refused, and its lobby names FloatingPot.dll.
Part 2: FloatingPot.dll on both -> P2 joins; in the pool level (21) the host plants Floating Pots (grass, water) and a
Cattail on one; P2 shows the same plants on the same tiles; P2 plants a Cattail (a dropped packet) on the host's
Floating Pot through its own clicks; no sync mismatch and nothing failed to build on P2.

  py -I tools/bot/scenarios/floatpot_2p.py [--dll PATH]

Leaves FloatingPot.dll in both copies' Mods (the state Part 2 needs). Prints PASS/FAIL; exit 1 on a FAIL.
"""
import argparse, os, shutil, sys, time
sys.stdout.reconfigure(encoding="utf-8", errors="replace")
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
os.environ.setdefault("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF42")
os.environ.setdefault("FUSIONMP_OFFSCREEN", "1")
os.environ.setdefault("FUSIONMP_NOPROBE", "1")
import fmp
import scenario_util as util

ROOT = os.environ["FUSIONMP_TEST_ROOT"]
FP, CATTAIL = 9126, 252
IP, PORT, PASSWORD = "127.0.0.1", 7777, "pw"
fails = []


def check(ok, what):
    print(("PASS " if ok else "FAIL ") + what, flush=True)
    if not ok: fails.append(what)


def until(what, timeout_s, fn):
    end = time.time() + timeout_s
    last = None
    while time.time() < end:
        ok, last = fn()
        if ok: return last
        time.sleep(0.5)
    raise RuntimeError(f"timed out: {what} (last: {last})")


def mods(copy): return os.path.join(ROOT, copy, "Mods", "FloatingPot.dll")


def place(dll, copies):
    for c in ("P1", "P2"):
        if c in copies: shutil.copy2(dll, mods(c))
        elif os.path.exists(mods(c)): os.remove(mods(c))


def start():
    fmp.launch(["P1", "P2"])
    p1, p2 = fmp.Copy("P1"), fmp.Copy("P2")
    for p in (p1, p2):
        fmp.wait_for(p, lambda s: s.get("scene") == "Main", timeout_s=150, interval_s=2)
        fmp.assert_isolated(p)
    time.sleep(2)
    p1.call("host", port=PORT, password=PASSWORD)
    time.sleep(1)
    p2.call("lobby-open")   # the refusal text is shown on the lobby screen
    p2.call("join", ip=IP, port=PORT, password=PASSWORD)
    return p1, p2


def part1(dll):
    print("--- part 1: mod on the host only", flush=True)
    place(dll, ["P1"])
    try:
        p1, p2 = start()
        st = until("P2 refused", 20, lambda: (lambda s: (s.get("state") == "Refused", s))(p2.call("status")))
        text = util.lobby_status(st) or ""
        check("FloatingPot.dll" in text, f"P2 refused, its lobby says: {text!r}")
    finally:
        fmp.kill()


def part2(dll):
    print("--- part 2: mod on both", flush=True)
    place(dll, ["P1", "P2"])
    try:
        p1, p2 = start()
        until("both in", 20, lambda: (lambda s: (len(s.get("players") or []) == 2, s.get("players")))(p1.call("status")))
        check(True, "P2 joined")
        p1.call("lobby-close")
        p1.call("enter-level", type=0, number=21, timeout_s=60)
        until("P2 on the card screen", 60, lambda: (lambda v: (v.get("onCardScreen") and v.get("phase") == "Picking", v.get("phase")))(p2.call("level")))
        p2.call("start")
        time.sleep(1.5)
        p1.call("start")
        until("P2 mirrors the level", 40, lambda: (lambda v: ((v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", v.get("gameStatus")))(p2.call("level")))
        p1.call("set-sun", sun=2000)
        p1.call("plant", type=FP, row=0, col=5); p1.call("plant", type=CATTAIL, row=0, col=5)
        p1.call("plant", type=FP, row=3, col=5)
        p1.call("plant", type=FP, row=1, col=6)
        time.sleep(3)

        def types(p, r, c): return [x["type"] for x in p.call("cell", row=r, col=c)["plants"] if x]
        for (r, c) in ((0, 5), (3, 5), (1, 6)):
            check(types(p2, r, c) == types(p1, r, c), f"P2 shows tile ({r},{c}) as the host: host {types(p1, r, c)}, P2 {types(p2, r, c)}")

        # P2 plants a Cattail packet on the host's Floating Pot on water by its own clicks.
        w = p1.call("box-world", row=2, col=8)
        p1.call("drop-card", type=CATTAIL, x=w["x"], y=w["y"])
        time.sleep(2.5)
        target = p2.call("box-world", row=3, col=5)
        for _ in range(3):
            d = next((d for d in p2.call("lawn").get("drops") or [] if d.get("plantType") == CATTAIL), None)
            if not d: break
            p2.call("fake-click", x=d["x"], y=d["y"]); time.sleep(0.8)
            p2.call("fake-click", x=target["x"], y=target["y"]); time.sleep(1.5)
            if CATTAIL in types(p1, 3, 5): break
        check(types(p1, 3, 5) == [FP, CATTAIL], f"P2 planted a Cattail on the host's Floating Pot: host {types(p1, 3, 5)}")
        time.sleep(2)
        check(types(p2, 3, 5) == [FP, CATTAIL], f"P2 shows it too: {types(p2, 3, 5)}")
        m = p2.call("level").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), f"no sync mismatch, nothing failed to build on P2 ({m.get('mismatchesSent')}, {m.get('failedCreates')})")
        p1.call("to-menu")
        time.sleep(3)
    finally:
        fmp.kill()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", default=os.path.join(HERE, "..", "..", "..", "src", "FloatingPot", "bin", "Release", "net6.0", "FloatingPot.dll"))
    ap.add_argument("--part", type=int, default=0, help="1 or 2 to run one part only")
    a = ap.parse_args()
    dll = os.path.abspath(a.dll)
    if not os.path.exists(dll): sys.exit(f"no {dll}")
    try:
        if a.part in (0, 1): part1(dll)
        if a.part in (0, 2): part2(dll)
    except Exception as e:  # noqa: BLE001
        check(False, f"stopped: {e}")
    print("FLOATPOT 2P " + ("PASSED" if not fails else "FAILED: " + "; ".join(fails)))
    sys.exit(1 if fails else 0)


if __name__ == "__main__":
    main()
