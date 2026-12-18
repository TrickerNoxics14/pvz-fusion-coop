"""Opening camera pan (2026-12-10): every copy starts the level's opening pan at the same host-clock moment and the pans run alike.
P1 hosts, P2 is the friend. The pan runs at a quarter of its speed on both copies (a test-only setting of the probe), so it can
be photographed half-way; the scenario puts the speed back after each level.
  1  launch P1 and P2, names, session
  2  adventure level 2 (card screen): P1's and P2's pans start within 0.15 s of each other; camera x agrees while they move;
     screenshots of both mid-pan; each player still has its own card screen afterwards
  3  conveyor level 27 (no card screen): the same checks
  4  a scripted friend that never loads: P1 waits about 10 s, then goes on; P2's pan still starts with P1's
  5  back to the menu, isolation checks
The numbers come from each copy's probe (`ending marks`): pan_hold, pan_release, pan_move, pan_end and pan_trace (wall ms, camera x).
Nothing is launched by this file's unit tests (tools/bot/test_pan_compare.py); the run needs the two test copies.

  py -I tools/bot/scenarios/intro_pan_2p.py [--allow-others] [--min-free-gb N]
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
import fakepeer  # noqa: E402
import pan_compare as pc  # noqa: E402
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
START_APART_S = 0.15    # the two pans start within this of each other (wall clock, one PC)
SLOW = 0.25
STEPS = {
    1: "launch P1 and P2, names, session",
    2: "level 2: both pans start within 0.15 s, camera x agrees while they move, screenshots mid-pan, own card screens",
    3: "conveyor level 27: the same checks",
    4: "a friend that never loads: the host waits about 10 s and goes on; the other friend's pan still starts with the host's",
    5: "back to the menu, isolation checks",
}
base.STEPS = STEPS


class IntroPan(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def ending(self, c, op="state", **kw):
        return self.call(c, "ending", op=op, **kw)

    def marks(self, c):
        return self.ending(c, "marks")

    def prepare(self):
        for c in COPIES:
            self.ending(c, "clear-marks")
            self.ending(c, "pan-slow", value=SLOW)

    def restore_speed(self):
        for c in COPIES:
            self.ending(c, "pan-slow", value=1.0)
            self.soft("speed", lambda c=c: self.call(c, "timescale", value=1.0))

    def wait_pans(self, what, timeout_s=40, copies=COPIES, shot=None):
        """Until every copy has finished its pan; a screenshot of all of them the moment the first one is moving."""
        took = {"done": shot is None}

        def probe():
            m = {c: self.marks(c) for c in copies}
            if not took["done"] and all("pan_move" in x for x in m.values()) and not any("pan_end" in x for x in m.values()):
                took["done"] = True
                self.soft("shot", lambda: self.shots(shot))
            return (None if all("pan_end" in x for x in m.values()) else str({c: pc.missing(x) for c, x in m.items()})), m
        m, _ = until(what, timeout_s, probe)
        return m

    def check_pans(self, label, m):
        for c in COPIES:
            miss = pc.missing(m[c])
            check(not miss, f"{label}: {c} stamped every pan mark (missing {miss})")
        m1, m2 = m["P1"], m["P2"]
        for c, x in (("P1", m1), ("P2", m2)):
            say(f"      {label}: {c} hold->release {(x['pan_release'] - x['pan_hold']) / 1000:.3f} s, release->move {(x['pan_move'] - x['pan_release']) / 1000:.3f} s, move->end {(x['pan_end'] - x['pan_move']) / 1000:.3f} s; first trace {x['pan_trace'][:3]}")
        for key, what in (("pan_release", "the held time is let go"), ("pan_move", "the camera starts to move"), ("pan_end", "the pan ends")):
            d = (m2[key] - m1[key]) / 1000.0
            say(f"      {label}: {what}: P2 is {d:+.3f} s from P1")
        for key, what in (("pan_release", "the held time is let go"), ("pan_move", "the camera starts to move")):
            d = (m2[key] - m1[key]) / 1000.0
            check(abs(d) <= START_APART_S, f"{label}: {what} on both within {START_APART_S} s ({d:+.3f} s)")
        held1 = (m1["pan_release"] - m1["pan_hold"]) / 1000.0
        held2 = (m2["pan_release"] - m2["pan_hold"]) / 1000.0
        say(f"      {label}: held P1 {held1:.2f} s, P2 {held2:.2f} s")
        check(held1 > 0.05 and held2 > 0.05, f"{label}: both copies were really held ({held1:.2f}, {held2:.2f} s)")
        t1, t2 = m1["pan_trace"], m2["pan_trace"]
        r = pc.compare(t1, t2, m1["pan_move"], m2["pan_move"], m1["pan_end"], m2["pan_end"])
        tol = pc.tolerance(r["travel_a"])
        say(f"      {label}: camera travel P1 {r['travel_a']:.2f} P2 {r['travel_b']:.2f}; {r['samples']} samples, largest difference {r['max_diff']:.3f} (allowed {tol:.3f})")
        check(r["travel_a"] > 0.5, f"{label}: the camera moved on P1 ({r['travel_a']:.2f})")
        check(abs(r["travel_a"] - r["travel_b"]) <= tol, f"{label}: the same travel on both")
        check(r["samples"] >= 10, f"{label}: enough common samples ({r['samples']})")
        check(r["max_diff"] <= tol, f"{label}: camera x agrees while the pans run ({r['max_diff']:.3f} <= {tol:.3f})")
        dend = (m2["pan_end"] - m1["pan_end"]) / 1000.0
        check(abs(dend) <= 0.35, f"{label}: the pans end together ({dend:+.3f} s)")
        return held1

    def same_preview(self, label):
        """The zombies shown on the card screen (Board/<kind>(Clone) objects, not lawn zombies) stand in the same places on both."""
        def zs(c):
            path = os.path.abspath(os.path.join(self.out, f"ui-preview-{label.replace(' ', '-')}-{c}.json"))
            self.call(c, "dump-ui", path=path)
            ns = json.load(open(path, encoding="utf-8"))["nodes"]
            return sorted((n["path"], round(n["pos"][0], 2), round(n["pos"][1], 2)) for n in ns
                          if n.get("active") and n["path"].startswith("Board/") and n["path"].count("/") == 1 and "Zombie" in n["path"])
        h, f = zs("P1"), zs("P2")
        say(f"      {label}: preview zombies P1 {h}; P2 {f}")
        check(h and len(h) == len(f) and all(a[0] == b[0] and abs(a[1] - b[1]) < 0.05 and abs(a[2] - b[2]) < 0.05 for a, b in zip(h, f)),
              f"{label}: the preview zombies stand in the same places on both ({len(h)} zombies)")

    def back_to_menu(self):
        self.soft("to menu", lambda: self.call("P1", "to-menu", timeout_s=40))
        self.wait_level("P2 left the level", "P2", lambda v: not v.get("board"), 40)

    def run(self, min_free_gb, allow_others=False):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.build_hash = self.bots["P1"].status().get("buildHash")
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")

        self.step(2)
        self.prepare()
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        m = self.wait_pans("both pans finished", 60, shot="pan-level-2-mid")
        self.check_pans("level 2", m)
        self.same_preview("level 2")
        self.wait_level("P2 on its own card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 30)
        check(self.level("P1").get("onCardScreen"), "P1 is on its own card screen")
        self.soft("shot", lambda: self.shots("pan-level-2-after"))
        self.restore_speed()
        self.back_to_menu()

        self.step(3)
        self.prepare()
        self.call("P1", "enter-level", type=0, number=27, timeout_s=60)
        m = self.wait_pans("both pans finished", 60, shot="pan-level-27-mid")
        self.check_pans("level 27", m)
        self.soft("shot", lambda: self.shots("pan-level-27-after"))
        self.restore_speed()
        self.back_to_menu()

        # A night level: its graves stand on the lawn during the pan too (Board.SetGrave, the same shared seed).
        self.prepare()
        self.call("P1", "enter-level", type=0, number=11, timeout_s=60)
        m = self.wait_pans("both pans finished", 60)
        self.same_preview("level 11")
        def graves(c):
            return sorted((g["row"], g["col"]) for g in self.call(c, "lawn").get("gridItems") or [] if "Grave" in str(g.get("class")))
        g1, g2 = graves("P1"), graves("P2")
        say(f"      level 11: graves P1 {g1}; P2 {g2}")
        check(g1 == g2, f"level 11: the graves stand in the same places on both ({len(g1)} graves)")
        self.soft("shot", lambda: self.shots("pan-level-11-after"))
        self.restore_speed()
        self.back_to_menu()

        self.step(4)
        slow = fakepeer.LevelBot("127.0.0.1", lvl.PORT, self.build_hash, "Slow", lvl.PASSWORD, unlocked=list(range(50)), never_load=True)
        slow.start()
        try:
            until("the scripted friend is in the session", 15, lambda: (None if slow.my_id is not None else "no id yet", None))
            self.prepare()
            # this step is about the wait; the pan stays slowed so there are enough samples to compare
            self.call("P1", "enter-level", type=0, number=2, timeout_s=90)
            m = self.wait_pans("both pans finished", 60)
            held = self.check_pans("level 2 with a friend that never loads", m)
            check(8.5 <= held <= 14.0, f"the host waited about 10 s for the friend that never loaded ({held:.2f} s)")
            self.soft("shot", lambda: self.shots("pan-waited"))
        finally:
            slow.stop()
        self.restore_speed()
        self.back_to_menu()

        self.step(5)
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "intro-pan-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            IntroPan(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("INTRO PAN RUN PASSED" if finished and clean else "INTRO PAN RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
