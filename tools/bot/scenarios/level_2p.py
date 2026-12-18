"""Milestone 2 end-to-end level run: two real copies (P1 hosts, P2 joins) and two scripted friends.

  py -I tools/bot/scenarios/level_2p.py [--min-free-gb N] [--out-dir DIR] [--dry-run]

Exit 0 and "SCENARIO OK" only when every check passes, no copy has a failed patch or logged an Error and the
owner's save is unchanged. Run it unsandboxed (it snapshots and compares the owner save). Cleanup (launch.ps1 -Kill,
log merge, owner-save.ps1 -Compare) always runs, as in lobby_4p.py, whose machinery this reuses.
"""
import argparse
import datetime
import os
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
BOT_DIR = os.path.dirname(HERE)
sys.path.insert(0, BOT_DIR)
sys.path.insert(0, HERE)
import fakepeer  # noqa: E402
import scenario_util as util  # noqa: E402
import lobby_4p as base  # noqa: E402

COPIES = ["P1", "P2"]
base.COPIES = COPIES          # cleanup and log merge look at these copies only
NAMES = {"P1": "Alice", "P2": "Bob"}
PORT, PASSWORD, IP = base.PORT, base.PASSWORD, base.IP
say, check, until, run_tool, pwsh, Failure = base.say, base.check, base.until, base.run_tool, base.pwsh, base.Failure

LEVEL_DAY = 2        # probe: day, card pick, not a tutorial
LEVEL_NIGHT = 11     # probe: night (graves), card pick
LEVEL_SOLO = 27      # probe: conveyor belt, no card pick
SLOTS = 14           # probe: every classic level

STEPS = {
    1: "snapshot the owner save, launch P1 and P2, names, lobbies",
    2: "P1 hosts; P2, the scripted friend Fay and the never-loading friend Gus join",
    3: f"P1 enters level {LEVEL_DAY}: both copies on the card screen with the same wave list and preview; shares 4/4/3/3",
    4: "picks: P1 takes a plant, P2 cannot take it; P2's own pick shows on P1",
    5: "P2 readies; Let's Rock before 30 s waits for Gus; after 30 s the second press starts without Gus",
    6: "P2 stays frozen for 60 s: its lawn only mirrors P1's (never more zombies than P1), no sync mismatch, saves blocked, no errors",
    7: "P1 returns to the menu: P2 is back in the lobby with 'The level is over.'",
    8: f"P1 enters night level {LEVEL_NIGHT}: same graves on both; Fay leaves while picking: shares split again",
    9: f"P1 enters conveyor level {LEVEL_SOLO}: P2 stays in the lobby with the solo line; it clears when P1 leaves",
    10: "final checks and screenshots",
}


class Scenario(base.Scenario):
    def __init__(self, out_dir):
        super().__init__(out_dir)
        self.bots = {c: base.Bot(c) for c in COPIES}
        self.friends = []
        self.n_shot = 0

    def step(self, n):
        say()
        say(f"--- step {n}: {STEPS[n]}")
        self.mark(f"step {n}: {STEPS[n]}")

    def level(self, c):
        return self.bots[c].call("level", timeout_s=30)

    def wait_level(self, what, c, ok, timeout_s=60):
        def probe():
            try:
                lv = self.level(c)
            except Exception as e:  # noqa: BLE001 - a copy busy loading answers late
                return f"{c} level: {e}", None
            return (None if ok(lv) else f"{c} level: {short(lv)}"), lv
        lv, _ = until(what, timeout_s, probe)
        return lv

    def shots(self, label):
        self.n_shot += 1
        folder = os.path.join(self.out, f"{self.n_shot:02d}-{label}")
        os.makedirs(folder, exist_ok=True)
        paths = []
        for c in self.live:
            p = os.path.join(folder, c + ".png")
            self.bots[c].call("screenshot", path=p)
            paths.append(p)
        grid = os.path.join(self.out, f"grid-{self.n_shot:02d}-{label}.png")
        code, _ = run_tool(pwsh(base.COMBINE, "-Inputs", ",".join(paths), "-Out", grid), 120, "combine-" + label, self.out)
        check(code == 0 and os.path.isfile(grid), f"combined screenshot written: {grid}")

    def to_menu_both(self):
        self.bots["P1"].call("to-menu", timeout_s=40)
        self.wait_level("P2 left the level", "P2", lambda lv: not lv.get("board") and lv.get("phase") in ("None", None), 30)

    # -- steps --

    def setup(self):
        self.live = list(COPIES)
        self.assert_isolated(COPIES)
        hashes = {}
        for c in COPIES:
            st = self.bots[c].status()
            hashes[c] = st.get("buildHash") or ""
            check(not st.get("failedPatches"), f"{c} has no failed patches ({st.get('failedPatches')})")
        first = hashes[COPIES[0]]   # a one-copy run (catch-up recover) has no P1
        check(len(set(hashes.values())) == 1 and first, "both copies have the same build hash")
        self.build_hash = first
        for c in COPIES:
            until(f"{c} is on the main menu", 90, lambda c=c: ((None if self.bots[c].status().get("menuEntryInstalled") else "no menu yet"), None))
            self.dismiss_disclaimer(c)
            check(self.bots[c].call("setname", name=NAMES[c]).get("name") == NAMES[c], f"{c} is named {NAMES[c]}")
            self.bots[c].call("mark", text=f"this log is copy {c}, now named {NAMES[c]}")
            self.bots[c].call("lobby-open")

    def step2(self):
        self.step(2)
        self.bots["P1"].call("host", port=PORT, password=PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        fay = fakepeer.LevelBot(IP, PORT, self.build_hash, "Fay", PASSWORD, unlocked=list(range(0, 400)), picks=[], ready=True)
        gus = fakepeer.LevelBot(IP, PORT, self.build_hash, "Gus", PASSWORD, never_load=True)
        for b in (fay, gus):
            b.start()
            time.sleep(1.0)   # join order: Fay before Gus
        self.friends = [fay, gus]
        until("Fay and Gus are in the session", 10,
              lambda: (None if len(self.bots["P1"].status().get("players") or []) == 4 else "not 4 players yet", None))
        self.fay, self.gus = fay, gus

    def step3(self):
        self.step(3)
        self.bots["P1"].call("lobby-close")
        info = self.bots["P1"].call("enter-level", type=0, number=LEVEL_DAY, timeout_s=60)
        check(info.get("status") == "Selecting", f"P1 is on the card screen ({info.get('status')})")
        self.t_enter = time.monotonic()
        p1 = self.wait_level("P1 started a level for everyone", "P1", lambda lv: lv.get("inLevel") and lv.get("players"), 15)
        p2 = self.wait_level("P2 followed onto the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        p1 = self.level("P1")
        check(p1["zombieHash"] == p2["zombieHash"], f"same wave list on both ({p1['zombieHash']} / {p2['zombieHash']}, {p1['waves']} waves)")
        same_rolls(p1, p2, ["InitZombieFromList"], "preview zombies")
        shares = {p["id"]: p["share"] for p in p2["players"]}
        check(shares == {0: 4, 1: 4, 2: 3, 3: 3}, f"shares 4/4/3/3 for {SLOTS} slots as P2 sees them: {shares}")
        check(p1["slots"] == 4 and p2["slots"] == 4, f"P1 and P2 each have 4 slots ({p1['slots']}, {p2['slots']})")
        self.lib1, self.lib2 = p1.get("library") or [], p2.get("library") or []
        check(len(self.lib1) >= 2 and len(self.lib2) >= 2, f"both libraries have plants ({self.lib1} / {self.lib2})")
        self.shots("card-screen")

    def step4(self):
        self.step(4)
        a = self.lib1[0]
        r = self.bots["P1"].call("pick", plant=a, extra=False)
        check(r.get("added"), f"P1 took plant {a}")
        self.wait_level(f"P2 sees P1 holding plant {a}", "P2",
                        lambda lv: any(p["id"] == 0 and str(a) in p["picks"] for p in lv.get("players") or []), 5)
        r = self.bots["P2"].call("pick", plant=a, extra=False)
        check(not r.get("added") and str(a) not in r.get("bank", []), f"P2 cannot take plant {a} (bank {r.get('bank')})")
        b = next(x for x in self.lib2 if x != a)
        r = self.bots["P2"].call("pick", plant=b, extra=False)
        check(r.get("added"), f"P2 took plant {b}")
        self.wait_level(f"P1 sees P2 holding plant {b}", "P1",
                        lambda lv: any(p["id"] == 1 and str(b) in p["picks"] for p in lv.get("players") or []), 5)
        self.shots("picks")

    def step5(self):
        self.step(5)
        self.bots["P2"].call("start")   # the joiner's Let's Rock is Ready
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 5)
        self.wait_level("P1 sees Fay loaded and ready", "P1", lambda lv: any(p["id"] == 2 and p["ready"] for p in lv.get("players") or []), 10)
        if time.monotonic() - self.t_enter < 25:
            self.bots["P1"].call("start")
            lv = self.wait_level("P1's start waits for Gus", "P1", lambda lv: lv.get("hostRefusal") == "Waiting for Gus to load.", 5)
            check(lv.get("onCardScreen"), "P1 is still on the card screen")
            self.shots("waiting-and-ready")
        wait = 31 - (time.monotonic() - self.t_enter)
        if wait > 0:
            say(f"  waiting {wait:.0f} s for the 30 s load wait")
            time.sleep(wait)
        self.bots["P1"].call("start")
        self.wait_level("P1 is told it can start without Gus", "P1",
                        lambda lv: lv.get("hostRefusal") == "Gus still hasn't loaded. Press Let's Rock again to start without them.", 5)
        self.bots["P1"].call("start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        until("Gus is told the level started without him", 10,
              lambda: (None if any(r == 4 for _, r in self.gus.ended) else f"gus ended={self.gus.ended}", None))
        self.wait_level("P2 started with the host and is frozen", "P2", lambda lv: lv.get("frozen") and lv.get("gameStatus") == "InGame", 20)
        self.shots("started")

    def step6(self):
        self.step(6)
        most = 0
        end = time.monotonic() + 60
        while time.monotonic() < end:
            p1z, p2z = self.level("P1").get("previewZombies", 0), self.level("P2").get("previewZombies", 0)
            check(p2z <= p1z + 1, f"P2 has no zombie of its own ({p2z} on P2, {p1z} on P1)")
            most = max(most, p2z)
            time.sleep(5)
        p2 = self.level("P2")
        check(p2.get("frozen"), "P2 still frozen after 60 s")
        mir = p2.get("mirror") or {}
        check(mir.get("friendOn") and mir.get("blocking"), f"P2 mirrors P1 with its own logic off ({mir})")
        check(mir.get("mismatchesSent", 1) == 0 and (self.level("P1").get("mirror") or {}).get("hostMismatches", 1) == 0, "no sync mismatch on either side")
        check(mir.get("failedCreates", 1) == 0, f"every host entity was made on P2 (failed: {mir.get('failedCreates')})")
        say(f"      P2 showed up to {most} zombies (mirrored)")
        self.assert_isolated(COPIES)
        self.shots("frozen-60s")

    def step7(self):
        self.step(7)
        self.to_menu_both()
        until("P2's lobby says the level is over", 10,
              lambda: (None if util.lobby_status(self.bots["P2"].status()) == "The level is over." else f"lobby: {util.lobby_status(self.bots['P2'].status())!r}", None))
        self.shots("level-over")

    def step8(self):
        self.step(8)
        self.bots["P2"].call("lobby-open")   # stays open as a friend would leave it
        self.bots["P1"].call("lobby-close")
        self.bots["P1"].call("enter-level", type=0, number=LEVEL_NIGHT, timeout_s=60)
        self.wait_level("P2 followed onto the night level's card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        time.sleep(2.0)   # graves are placed in Board.Start, a frame later
        p1, p2 = self.level("P1"), self.level("P2")
        check(p1["graves"] > 0, f"P1 has graves on the night level ({p1['graves']})")
        check(p1["graveHash"] == p2["graveHash"] and p1["graves"] == p2["graves"], f"same graves on both ({p1['graves']}/{p2['graves']})")
        same_rolls(p1, p2, ["InitZombieFromList", "SetGrave"], "night preview and graves")
        self.shots("night")
        self.fay.stop()
        self.wait_level("shares split again after Fay left", "P2",
                        lambda lv: {p["id"]: p["share"] for p in lv.get("players") or []} == {0: 5, 1: 5, 3: 4}, 10)
        self.to_menu_both()

    def step9(self):
        self.step(9)
        self.bots["P1"].call("enter-level", type=0, number=LEVEL_SOLO, timeout_s=60)
        want = "Alice is playing a level alone. You'll be back here when it ends."
        until("P2 shows the solo line", 15,
              lambda: (None if util.lobby_status(self.bots["P2"].status()) == want else f"lobby: {util.lobby_status(self.bots['P2'].status())!r}", None))
        check(not self.level("P2").get("board"), "P2 did not load the conveyor level")
        self.shots("solo")
        self.bots["P1"].call("to-menu", timeout_s=40)
        until("P2's solo line clears", 15,
              lambda: (None if util.lobby_status(self.bots["P2"].status()) != want else "still showing", None))

    def step10(self):
        self.step(10)
        self.assert_isolated(COPIES)
        for c in COPIES:
            st = self.bots[c].status()
            check(not st.get("failedPatches"), f"{c} still has no failed patches")
        self.shots("final")
        self.mark("scenario checks passed")
        time.sleep(0.5)

    def run(self, min_free_gb, allow_others=False):
        say()
        say(f"--- step 1: {STEPS[1]}")
        cmd = pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        try:
            self.setup()
            for s in (self.step2, self.step3, self.step4, self.step5, self.step6, self.step7, self.step8, self.step9, self.step10):
                s()
        finally:
            for f in self.friends:
                try:
                    f.stop()
                except Exception:  # noqa: BLE001
                    pass


def same_rolls(p1, p2, calls, what):
    """The preview zombies are almanac models (no Zombie component), so they are compared by the random rolls that placed them:
    the same seed and the same fingerprint after the call on both copies = the same positions."""
    a, b = p1.get("seedChecks") or {}, p2.get("seedChecks") or {}
    for call in calls:
        check(call in a and call in b and a[call] == b[call], f"{what}: same random rolls in {call} on both ({a.get(call)} / {b.get(call)})")


def short(lv):
    if not isinstance(lv, dict):
        return repr(lv)
    keys = ("gameStatus", "phase", "onCardScreen", "frozen", "inLevel", "started", "hostRefusal", "board")
    return ", ".join(f"{k}={lv.get(k)}" for k in keys if k in lv)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Milestone 2 level scenario (2 real copies + 2 scripted friends).")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--allow-others", action="store_true", help="pass -AllowOthers to launch.ps1 (only with the owner's say; the memory gate still applies)")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "level-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if args.dry_run:
        for n, t in STEPS.items():
            say(f"  step {n}: {t}")
        say(f"  output folder: {out_dir}")
        return 0
    if os.path.exists(base.DIRTY_FLAG):
        say(f"REFUSED: {base.DIRTY_FLAG} exists; run launch.ps1 -Kill and owner-save.ps1 -Compare first.")
        return 2
    if base.something_listens(PORT):
        say(f"REFUSED: something already listens on {IP}:{PORT}")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    passed, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = run_tool(pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            logs_before = util.snapshot_logs(base.ROOT, COPIES)
            Scenario(out_dir).run(args.min_free_gb, args.allow_others)
            passed = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:  # noqa: BLE001
            say(f"FAIL: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SCENARIO OK" if passed and clean else "SCENARIO FAILED")
    return 0 if passed and clean else 1


if __name__ == "__main__":
    sys.exit(main())
