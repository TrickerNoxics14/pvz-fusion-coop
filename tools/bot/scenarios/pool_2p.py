"""Whose plants friends pick from. One copy's test save is cut down to "only level 1 done" and put back afterwards.
  --mode off  P2 is the newer player, the setting is off: P2's list is the host's, and it picks and plants a Chomper.
  --mode on   P1 is the newer player, the setting is on: P2 picks its own Chomper; P1 shows its card.

  py -I tools/bot/scenarios/pool_2p.py --mode off|on [--allow-others] [--min-free-gb N]
"""
import argparse
import datetime
import json
import os
import shutil
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import play_2p as play  # noqa: E402
import reward_2p  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
CHOMPER = 5


def cut_down(copy):
    path = os.path.join(reward_2p.save_dir(copy), "playerData.json")
    with open(path, encoding="utf-8-sig") as f:
        d = json.load(f)
    d["advLevelCompleted"] = [i == 1 and v for i, v in enumerate(d["advLevelCompleted"])]
    d["advLevel"] = 2
    with open(path, "w", encoding="utf-8") as f:
        json.dump(d, f)


class Pool(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def library(self, c):
        return sorted(int(x) for x in self.level(c).get("library") or [])

    def run(self, mode, min_free_gb, allow_others):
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
        self.call("P1", "lobby-set", friendsOwn="1" if mode == "on" else "0")
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.step(3)
        time.sleep(1.0)
        l1, l2 = self.library("P1"), self.library("P2")
        say(f"      lists: P1 {l1}; P2 {l2}")
        newer = "P2" if mode == "off" else "P1"
        if mode == "off":
            check(CHOMPER in l1 and l1 == l2, "P2's list is the host's")
        else:
            check(CHOMPER not in l1 and CHOMPER in l2, "P2 has its own plants; the host lacks the Chomper")
        self.call("P2", "pick", plant=CHOMPER, extra=False)
        until("the host accepts P2's Chomper", 8, lambda: (lambda v: (None if any(p["id"] == 1 and str(CHOMPER) in p["picks"] for p in v.get("players") or []) else str(v.get("players")), None))(self.level("P1")))
        time.sleep(1.0)
        self.soft("shot", lambda: self.shots("picked"))
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)
        self.call("P1", "set-sun", sun=1000)
        self.request(CHOMPER, 2, 2, "Ok")
        self.soft("shot", lambda: self.shots("planted"))
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), f"no sync mismatch ({newer} is the newer player)")
        if mode == "off":
            # The friend closes the level from inside its own game, then plays alone: only its own plants again.
            self.call("P2", "to-menu")
            until("P2 left the session", 15, lambda: (None if not self.level("P2").get("inLevel") else "still in", None))
            time.sleep(4.0)
            self.call("P2", "enter-level", type=0, number=2, timeout_s=60)
            self.wait_level("P2 alone on the card screen", "P2", lambda v: v.get("onCardScreen"), 60)
            time.sleep(1.0)
            alone = self.library("P2")
            say(f"      P2 alone: {alone}")
            check(CHOMPER not in alone and alone != l1, "alone, P2 has only its own plants again")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--mode", choices=("off", "on"), required=True)
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", f"pool{args.mode}-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    base.STEPS = {1: "launch", 2: "level 2", 3: "pick and plant"}
    kept = {c: os.path.join(out_dir, "kept-save-" + c) for c in COPIES}
    for c in COPIES:
        shutil.copytree(reward_2p.save_dir(c), kept[c])
    cut_down("P2" if args.mode == "off" else "P1")
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Pool(out_dir).run(args.mode, args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
            for c in COPIES:
                shutil.rmtree(reward_2p.save_dir(c))
                shutil.copytree(kept[c], reward_2p.save_dir(c))
        say("POOL RUN PASSED" if finished and clean else "POOL RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
