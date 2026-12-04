"""Gift boxes together: on level 2 the host opens two gift boxes; P2's garden file must gain the same plants.
Both test copies' saves are put back afterwards.

  py -I tools/bot/scenarios/gift_2p.py [--allow-others] [--min-free-gb N]
"""
import argparse
import datetime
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
import probe_win  # noqa: E402
import reward_2p  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
base.STEPS = {1: "launch", 2: "level 2 together", 3: "two gift boxes", 4: "compare gardens"}


def garden(c):
    d = probe_win.read(reward_2p.save_dir(c)).get("GardenUnifiedData.json") or {}
    return [p["thePlantType"] for p in d.get("allPlants") or []]


class Gifts(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def run(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        start = {c: garden(c) for c in COPIES}
        say(f"      gardens before: {start}")
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=0, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)
        self.call("P1", "timescale", value=1.0)

        self.step(3)
        for i in range(2):
            self.call("P1", "drop", kind="gift", type=0)
            time.sleep(2.0)
            self.call("P1", "fake-click", x=0.0, y=0.0)
            until(f"box {i + 1}: P2's garden file has {i + 1} new plant(s)", 15, lambda n=i + 1: (None if len(garden("P2")) == len(start["P2"]) + n else str(garden("P2")), None))
            self.soft("shot", lambda: self.shots(f"gift{i + 1}"))

        self.step(4)
        text = ""
        for line in open(self.newest_log("P1"), encoding="utf-8", errors="replace"):
            if "gift: the host got" in line:
                text += line
        host = [l.rsplit(" ", 1)[1].strip() for l in text.splitlines()]
        got = garden("P2")[len(start["P2"]):]
        friend = []
        for line in open(self.newest_log("P2"), encoding="utf-8", errors="replace"):
            if "added to the garden (asked" in line:
                friend.append(line.split("gift: ")[1].split(" added")[0])
        say(f"      host got {host}; P2 saved {friend} (types in the file: {got})")
        check(len(host) == 2 and host == friend, "P2 got the same two plants as the host")
        check(len(got) == 2, "both are in P2's garden file")
        mine = garden("P1")
        check(len(mine) >= 2 and mine[-2:] == got, f"the host's garden file has the same two ({mine})")
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), "no sync mismatch")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)

    def newest_log(self, c):
        d = os.path.join(base.ROOT, c, "UserData", "FusionMP", "logs")
        return max((os.path.join(d, f) for f in os.listdir(d) if f.endswith(".log")), key=os.path.getmtime)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "gift-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    kept = {c: os.path.join(out_dir, "kept-save-" + c) for c in COPIES}
    for c in COPIES:
        shutil.copytree(reward_2p.save_dir(c), kept[c])
    base.STEPS = {1: "launch", 2: "level 2 together", 3: "two gift boxes", 4: "compare gardens"}
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Gifts(out_dir).run(args.min_free_gb, args.allow_others)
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
        say("GIFT RUN PASSED" if finished and clean else "GIFT RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
