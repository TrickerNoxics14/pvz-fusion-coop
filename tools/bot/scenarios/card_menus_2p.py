"""Card screen menus together (owner 2026-12-10, goals 8-10). P1 hosts, P2 is the friend.
  8: P2 opens the game's Almanac on the card screen; the host starts: the friend's level waits until the Almanac is closed.
     Ending the host's level with the Almanac open returns P2 to the lobby with no menu left over.
  9: Main Menu on P2's card screen asks "Leave the session?" (once); Stay keeps everything; Leave leaves as the pause menu's
     Leave does. The host's own Main Menu never asks.
  10: a level without a card pick: P2's strip with Leave shows at once, turns into the playing text when the host starts;
     Leave on the strip frees the host.

  py -I tools/bot/scenarios/card_menus_2p.py [--allow-others] [--min-free-gb N]
"""
import argparse
import datetime
import os
import signal
import sys
import threading
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
STEPS = {
    1: "launch P1 and P2",
    2: "P1 hosts, P2 joins; level 0-2, P2 on the card screen",
    3: "goal 8: P2 opens the Almanac; the host starts; P2's level waits; closing the Almanac starts it",
    4: "goal 8b: the host ends its level with P2 in the Almanac: P2 is back in the lobby, no menu left over",
    5: "goal 9: Main Menu on P2's card screen asks once; Stay keeps it; Leave leaves; the host never asks",
    6: "goal 10a: hammer level (no card pick): P2's strip with Leave shows at once, then turns into the playing text",
    7: "goal 10b: 2048 level: Leave on the strip leaves; the host is not held",
    8: "back to the menu, isolation checks",
}
base.STEPS = STEPS
SUNFLOWER, PEASHOOTER = 1, 0
HAMMER_LEVEL, LEVEL_2048 = 123, 135


class CardMenus(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def cm(self, c, op="state"):
        return self.call(c, "card-menu", op=op)

    def wait_cm(self, what, c, ok, timeout_s=10):
        def probe():
            s = self.cm(c)
            return (None if ok(s) else str(s)), s
        s, _ = until(what, timeout_s, probe)
        return s

    def card_screen(self, number=2):
        self.call("P1", "enter-level", type=0, number=number, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)

    def pick_and_start_host(self):
        self.call("P1", "pick", plant=SUNFLOWER, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")

    def stall_host(self, seconds):
        # Its own connection to P1: one bot connection must not be shared by two threads (replies would cross).
        own = type(self.bots["P1"])("P1")
        t = threading.Thread(target=lambda: own.call("stall", seconds=seconds, timeout_s=seconds + 30), daemon=True)
        t.start()
        return t

    def rejoin(self):
        self.soft("P1 to menu", lambda: self.call("P1", "to-menu", timeout_s=40))
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")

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
        self.card_screen()

        self.step(3)
        s = self.cm("P2", "almanac-open")
        say(f"      P2 status with the Almanac open: {s['status']}, layers {s['layers']}")
        check(s["almanacUp"] and s["board"], f"P2's Almanac is open ({s['layers']})")
        self.soft("shot", lambda: self.shots("almanac-open"))
        self.pick_and_start_host()
        self.wait_level("P1 started", "P1", lambda v: v.get("started"), 20)
        t0 = time.time()
        while time.time() - t0 < 4:
            s = self.cm("P2")
            f = (self.level("P2").get("mirror") or {})
            check(s["almanacUp"] and not f.get("friendOn") and not s["frozen"], f"P2's level has not started behind the Almanac ({s['status']}, mirror {f.get('friendOn')}, frozen {s['frozen']})")
            time.sleep(0.5)
        self.cm("P2", "almanac-close")
        v = self.wait_level("P2's level starts once the Almanac is closed", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 10)
        f, h = v.get("mirror") or {}, self.level("P1").get("mirror") or {}
        check(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"), f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")
        self.soft("shot", lambda: self.shots("almanac-closed-started"))

        self.step(4)
        self.call("P1", "to-menu", timeout_s=40)
        self.wait_level("P2 left the finished level", "P2", lambda v: not v.get("board"), 30)
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen again", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.cm("P2", "almanac-open")
        self.call("P1", "to-menu", timeout_s=40)
        s = self.wait_cm("P2 back in the lobby, no board", "P2", lambda s: not s["board"], 30)
        check(s["joined"] and not s["almanacUp"] and not s["askUp"], f"P2 is still in the session with no Almanac or question left ({s['layers']})")
        self.soft("shot", lambda: self.shots("host-ended-with-almanac"))
        self.card_screen()

        self.step(5)
        s = self.cm("P2", "main-menu")
        check(s["joined"] and s["board"] and s["askUp"] and s["askText"] == "Leave the session?", f"Main Menu asks first ({s})")
        self.soft("shot", lambda: self.shots("main-menu-question"))
        s = self.cm("P2", "main-menu")
        check(s["joined"] and s["board"] and s["askUp"], f"a second press does not leave or ask twice ({s})")
        s = self.cm("P2", "ask-stay")
        check(not s["askUp"] and s["joined"] and s["board"] and s["onCardScreen"], f"Stay keeps the card screen ({s})")
        check(len(self.level("P1").get("players") or []) == 2, "P1 still sees both players")
        self.cm("P2", "main-menu")
        self.cm("P2", "ask-leave")
        s = self.wait_cm("P2 left", "P2", lambda s: not s["joined"], 10)
        self.wait_level("P2 reached the menu", "P2", lambda v: not v.get("board"), 30)
        v1 = self.level("P1")
        check(len(v1.get("players") or []) == 1, f"P1 has no friend left ({len(v1.get('players') or [])})")
        s1 = self.cm("P1")
        check(s1["board"] and s1["onCardScreen"], f"P1 is on its card screen ({s1})")
        self.cm("P1", "main-menu")
        s1 = self.cm("P1")
        check(not s1["askUp"], "the host's own Main Menu never asks")
        self.wait_level("P1 at the menu", "P1", lambda v: not v.get("board"), 30)

        self.step(6)
        self.rejoin()
        self.call("P1", "enter-level", type=1, number=HAMMER_LEVEL, timeout_s=60)
        th = self.stall_host(15)
        s = self.wait_cm("P2 shows the strip with Leave while the host waits", "P2", lambda s: s["frozen"] and s["strip"]["leave"], 40)
        check(s["strip"]["text"].startswith("Waiting for ") and s["strip"]["text"].endswith(" to start..."), f"the strip says it is waiting ({s['strip']})")
        self.soft("shot", lambda: self.shots("hammer-waiting-strip"))
        th.join(timeout=40)
        self.wait_level("P1 started", "P1", lambda v: v.get("started"), 30)
        s = self.wait_cm("the strip turns into the playing text", "P2", lambda s: s["strip"]["text"] and not s["strip"]["text"].startswith("Waiting for"), 15)
        check(s["strip"]["leave"], "Leave stays on the strip")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn"), 15)
        self.soft("shot", lambda: self.shots("hammer-playing-strip"))

        self.step(7)
        self.rejoin()
        self.call("P1", "enter-level", type=1, number=LEVEL_2048, timeout_s=60)
        th = self.stall_host(15)
        self.wait_cm("P2 shows the strip with Leave", "P2", lambda s: s["frozen"] and s["strip"]["leave"], 40)
        self.soft("shot", lambda: self.shots("2048-waiting-strip"))
        s = self.cm("P2", "strip-leave")
        self.wait_cm("P2 left", "P2", lambda s: not s["joined"], 10)
        self.wait_level("P2 reached the menu", "P2", lambda v: not v.get("board"), 30)
        th.join(timeout=40)
        w = self.call("P1", "waiting")
        check(not w["for"] and w["timeScale"] > 0, f"the host is not held after the leave ({w})")
        check(len(self.level("P1").get("players") or []) == 1, "P1 has no friend left")

        self.step(8)
        self.soft("to menu", lambda: self.call("P1", "to-menu", timeout_s=40))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "card-menus-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            CardMenus(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("CARD MENUS RUN PASSED" if finished and clean else "CARD MENUS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
