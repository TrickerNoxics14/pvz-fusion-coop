"""A friend's Q / W / T / F1 hotkeys and damage numbers follow the friend's own toggles (co-op menus, goals 5 and 6).
  Level 2 together; P1 hosts, P2 is the friend. P1 plants a Peashooter and spawns a zombie so real damage numbers fly.
  A: P2's Q cycles plant health 0,1,2,0; W flips zombie health; T flips bullet damage (the game's DamageHUD shows with
     P2's own bullet-damage toggle on); F1 hides both HUD canvases and again shows them; nothing reaches P1.
  Pause: with P1's pause menu up P2's own menu is up and Q still cycles (the game's hotkey code runs while paused).
  D: F1 hidden, then P2 leaves: after its main menu both canvases are at alpha 1 again.
  B: P2 damagePop=false: pops are skipped, not shown; damagePop=true: shown again.
  P1's own toggle: P1 damagePop=false: P1 sees none, P2 (toggle on) still shows them, swallowed rises with sent, P1's
     toggle still reads false (Stage B).
  C: neither copy's saved files change (only memory toggles were set).
  Screenshots at each step; no sync mismatch.

  py -I tools/bot/scenarios/hotkeys_pops_2p.py [--allow-others] [--min-free-gb N]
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
import probe_win  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
STEPS = {
    1: "launch P1 and P2",
    2: "P1 hosts, P2 joins; level 2 together; a Peashooter and a zombie on P1's lawn; P2's save snapshot",
    3: "A: P2's Q, W, T and F1 do what they do alone; P1 unchanged",
    4: "P1 pauses: P2's own pause menu is up and Q still cycles",
    5: "D: F1 hidden, then P2 leaves: the HUD is back at the main menu",
    6: "B: rejoin; P2's own damagePop off: pops skipped, not shown; on: shown again",
    7: "P1's own damagePop off: P1 shows none, P2 still does; P1's toggle reads false after the damage",
    8: "C: neither copy's save changed; no sync mismatch",
    9: "back to the menu, isolation checks",
}
base.STEPS = STEPS
PEASHOOTER, NORMAL_ZOMBIE = 0, 0
QKEY, WKEY, TKEY, F1KEY = "Q", "W", "T", "F1"


def save_dir(c):
    return os.path.join(base.ROOT, c, "UserData", "FusionMP", "TestSave")


class HotkeysPops(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def hk(self, c):
        return self.call(c, "hotkeys")

    def pops(self, c):
        return self.call(c, "pops")

    def press(self, c, key):
        """One key press, then wait for its frame to pass (a second pending key is refused)."""
        self.call(c, "fake-key", key=key)
        time.sleep(0.4)

    def wait_hk(self, what, c, ok, timeout_s=6):
        def probe():
            s = self.hk(c)
            return (None if ok(s) else str(s)), s
        s, _ = until(what, timeout_s, probe)
        return s

    def zombie_and_shooter(self):
        self.call("P1", "set-sun", sun=5000)
        self.soft("plant", lambda: self.call("P1", "plant", type=PEASHOOTER, row=2, col=2))
        got = self.call("P1", "mirror-test-spawn", kind="zombie", type=NORMAL_ZOMBIE, row=2)
        check(got.get("made"), f"P1 made a zombie in row 2 ({got.get('made')})")

    def run(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=1, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)
        self.call("P1", "timescale", value=1.0)
        self.zombie_and_shooter()
        until("P2 shows P1's zombie", 8, lambda: (None if len(mir.living(self.call("P2", "lawn"))) >= 1 else "not yet", None))
        before = {c: probe_win.read(save_dir(c)) for c in COPIES}
        self.soft("shot", lambda: self.shots("running"))

        self.step(3)
        base2 = self.hk("P2")
        base1 = self.hk("P1")
        check(base2["active"], f"P2 is a friend in a live level view ({base2})")
        q0 = base2["plantHealth"]
        for i in range(3):
            self.press("P2", QKEY)
            now = self.hk("P2")["plantHealth"]
            check(now == (q0 + i + 1) % 3, f"Q press {i + 1}: plant health {q0} -> {now}")
        self.press("P2", WKEY)
        check(self.hk("P2")["zombieHealth"] != base2["zombieHealth"], "W flips zombie health on P2")
        self.soft("shot", lambda: self.shots("zombie-health"))
        self.press("P2", WKEY)
        check(self.hk("P2")["zombieHealth"] == base2["zombieHealth"], "W again flips it back")
        self.press("P2", TKEY)
        t = self.hk("P2")
        check(t["bulletDamage"] != base2["bulletDamage"], f"T flips bullet damage on P2 ({t})")
        self.soft("shot", lambda: self.shots("bullet-damage"))
        self.press("P2", TKEY)
        check(self.hk("P2")["bulletDamage"] == base2["bulletDamage"], "T again flips it back")
        self.press("P2", F1KEY)
        h = self.hk("P2")
        check(h["uiAlpha"] == 0 and h["uiAlphaUp"] == 0 and h["uiHidden"], f"F1 hides both HUD canvases ({h})")
        self.soft("shot", lambda: self.shots("ui-hidden"))
        self.press("P2", F1KEY)
        h = self.hk("P2")
        check(h["uiAlpha"] == 1 and h["uiAlphaUp"] == 1 and not h["uiHidden"], f"F1 again shows them ({h})")
        a1 = self.hk("P1")
        check(all(a1[k] == base1[k] for k in ("plantHealth", "zombieHealth", "bulletDamage", "uiAlpha", "uiAlphaUp")), f"P1 is unchanged by P2's keys ({base1} -> {a1})")

        self.step(4)
        s = self.call("P1", "guest-pause", op="open")
        check(s["where"] == 2, f"P1's pause menu is open ({s})")
        until("P2's pause menu opens", 8, lambda: (None if self.call("P2", "guest-pause")["where"] == 2 else "not yet", None))
        before_q = self.hk("P2")["plantHealth"]
        self.press("P2", QKEY)
        after_q = self.hk("P2")["plantHealth"]
        check(after_q == (before_q + 1) % 3, f"Q still cycles under the pause menu ({before_q} -> {after_q})")
        self.soft("shot", lambda: self.shots("hotkey-under-pause"))
        self.call("P1", "guest-pause", op="resume")
        until("P2's menu closes", 8, lambda: (None if self.call("P2", "guest-pause")["where"] == 0 else "not yet", None))

        self.step(5)
        self.press("P2", F1KEY)
        check(self.hk("P2")["uiHidden"], "P2's HUD is hidden")
        self.call("P2", "leave")
        self.wait_level("P2 back at the menu", "P2", lambda v: not v.get("board"), 30)
        h = self.hk("P2")
        check(h["uiAlpha"] in (1, None) and h["uiAlphaUp"] in (1, None) and not h["uiHidden"], f"the HUD is back at P2's main menu ({h})")
        self.soft("shot", lambda: self.shots("hud-back-after-leave"))

        self.step(6)
        self.join("P2")
        self.wait_session("P2 back in", COPIES, 15)
        # A rejoining friend lands on the card screen with its saved cards (goal 11) and presses Start again, as late_2p does.
        self.wait_level("P2 on the card screen again", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 90)
        self.call("P2", "start")
        self.wait_level("P2 mirrors again", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        self.zombie_and_shooter()
        time.sleep(3.0)
        p0 = self.pops("P2")
        self.call("P2", "config", key="damagePop", value=True)
        time.sleep(0.2)
        self.call("P2", "config", key="damagePop", value=False)
        until("pops arrive and are skipped on P2", 40, lambda: (None if self.pops("P2")["skipped"] > p0["skipped"] else "no skipped pop yet", None))
        p1 = self.pops("P2")
        check(p1["shown"] == p0["shown"], f"P2 shows no pop with its toggle off ({p0} -> {p1})")
        self.call("P2", "config", key="damagePop", value=True)
        self.zombie_and_shooter()
        until("P2 shows pops again", 40, lambda: (None if self.pops("P2")["shown"] > p1["shown"] else "no shown pop yet", None))
        p2 = self.pops("P2")
        time.sleep(2.0)
        check(self.pops("P2")["skipped"] == p2["skipped"], f"skipped stops rising with the toggle on ({p2} -> {self.pops('P2')})")
        self.soft("shot", lambda: self.shots("pops-follow-the-friend"))

        self.step(7)
        self.call("P1", "config", key="damagePop", value=False)
        s0, w0, sh0 = self.pops("P1")["sent"], self.pops("P1")["swallowed"], self.pops("P2")["shown"]
        self.zombie_and_shooter()
        until("P2 still shows the host's pops", 40, lambda: (None if self.pops("P2")["shown"] > sh0 else "no shown pop yet", None))
        pp = self.pops("P1")
        say(f"      P1 pops: {pp} (before sent {s0}, swallowed {w0})")
        check(pp["swallowed"] > w0 and pp["sent"] > s0, f"Stage B: pops were sent and the host's own were swallowed ({pp})")
        check(self.call("P1", "config", key="damagePop")["value"] is False, "P1's own toggle still reads false after the damage")
        self.soft("shot", lambda: self.shots("host-toggle-off"))
        self.call("P1", "config", key="damagePop", value=True)

        self.step(8)
        for c in COPIES:
            out = []
            probe_win.diff(before[c], probe_win.read(save_dir(c)), "", out)
            check(not out, f"{c}: the saved files are unchanged ({out})")
        f = self.level("P2").get("mirror") or {}
        hm = self.level("P1").get("mirror") or {}
        check(not f.get("mismatchesSent") and not hm.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{hm.get('hostMismatches')}/{f.get('failedCreates')})")

        self.step(9)
        self.soft("to menu", lambda: self.call("P1", "to-menu", timeout_s=40))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "hotkeys-pops-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            HotkeysPops(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("HOTKEYS POPS RUN PASSED" if finished and clean else "HOTKEYS POPS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
