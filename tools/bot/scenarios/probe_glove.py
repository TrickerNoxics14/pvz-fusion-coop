"""Glove probe (one copy): the game's own glove clicks move a Peashooter, move it onto another to fuse, and what each
changes (plants, sun, the glove's cooldown). Records only.

  py -I tools/bot/scenarios/probe_glove.py [--allow-others] [--min-free-gb N]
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

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, Failure = base.say, base.Failure
COL_X, ROW_Y = play.COL_X, play.ROW_Y
base.STEPS = {1: "launch", 2: "level 2", 3: "glove moves", 4: "leave"}


class Probe(play.Play):
    def state(self, label):
        b = self.call("P1", "bank")
        p = [(q["type"], q["row"], q["col"], q["id"]) for q in self.call("P1", "play").get("plants") or []]
        say(f"      {label}: plants {p} sun {b.get('sun')} glove cd {b.get('gloveCd')}/{b.get('gloveFullCd')} avail {b.get('gloveAvailable')} mouse {b.get('mouse')}")
        return b

    def glove(self, src, dst, label):
        b = self.call("P1", "bank")
        self.click("P1", b["gloveX"], b["gloveY"], wait=0.7)
        self.state(label + " glove picked up")
        self.click("P1", COL_X(src[1]), ROW_Y(src[0]), wait=0.7)
        self.state(label + " plant picked")
        self.click("P1", COL_X(dst[1]), ROW_Y(dst[0]), wait=1.0)
        self.state(label + " placed")

    def probe(self, min_free_gb, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P1 on the card screen", "P1", lambda lv: lv.get("onCardScreen"), 60)
        self.call("P1", "pick", plant=0, extra=False)
        self.call("P1", "start")
        self.wait_level("level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 25)
        self.call("P1", "set-sun", sun=3000)
        for r, c in ((1, 1), (3, 1)):
            say(f"      plant: {self.call('P1', 'plant', type=0, row=r, col=c)}")
        time.sleep(0.5)
        self.state("start")
        say(f"      move: {self.call('P1', 'glove-move', row=1, col=1, torow=1, tocol=3)}")
        time.sleep(1)
        self.state("after move")
        self.soft("shot", lambda: self.shots("moved"))
        say(f"      fuse: {self.call('P1', 'glove-move', row=1, col=3, torow=3, tocol=1)}")
        time.sleep(1)
        self.state("after fuse")
        self.soft("shot", lambda: self.shots("fused"))
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(["P1"])


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "probeglove-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Probe(out_dir).probe(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("PROBE RUN FINISHED" if finished and clean else "PROBE RUN STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
