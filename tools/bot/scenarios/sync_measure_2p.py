"""Real-sync measurement (M0): how far is the guest's SCREEN from the host's? Two real copies (P1 hosts, P2 joins; windows
visible, nothing off-screen). Plays a normal Adventure level with zombies for about 40 s and then conveyor challenge 27 for about
40 s. Both copies record what they draw, frame by frame (bot command "drawn"), in windows; the two recordings are joined by the
host's ids and the host's clock (the host's rows interpolated to the host time the guest shows) and the metrics are printed
and written to metrics.json: animation phase, position, rotation, scale and flip per kind of thing; belt card |dx| while
moving and at rest, belt order, cards on one side only, belt surface scroll.

It reports only: it fails on harness errors (a launch, a join, a level that does not start), never on the numbers, unless
--assert-belt is given (it fails when the belt's p95 |dx| is over 2 units or the belt order differs anywhere) or --assert-anim
(it fails when the Adventure lawn's plant, zombie or mower animation phase p95 is over 0.04 cycles, or its bullet position p95
is over 0.1 units, or a kind was never compared; real sync M2).

  py -I tools/bot/scenarios/sync_measure_2p.py [--assert-belt] [--assert-anim] [--windows N] [--frames N] [--skip-adventure] [--skip-conveyor]
                                                [--allow-others] [--min-free-gb N] [--out-dir DIR]
"""
import argparse
import datetime
import json
import os
import signal
import sys
import time
import traceback

os.environ.setdefault("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF42")
# windows stay visible: no FUSIONMP_OFFSCREEN

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import play_2p as play  # noqa: E402
import sync_metrics as sm  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
base.STEPS = {1: "launch", 2: "host, join, Adventure level 2", 3: "plant, wait for zombies", 4: "record the lawn",
              5: "conveyor challenge 27", 6: "record the belt (moving, then at rest)", 7: "metrics and leave"}
PEASHOOTER, SUNFLOWER = play.PEASHOOTER, play.SUNFLOWER
RECORD_GAP_S = 3.0


class Measure(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def window(self, frames, label):
        """Both copies record `frames` frames at once; returns (host frames, guest frames) and saves them."""
        for c in ("P1", "P2"):
            self.call(c, "drawn", frames=frames)
        got = {"P1": [], "P2": []}
        pending = {"P1", "P2"}
        end = time.monotonic() + frames / 8.0 + 30   # even a slow copy (8 fps) finishes
        while pending and time.monotonic() < end:
            time.sleep(1.0)
            for c in sorted(pending):
                while True:   # the copy hands out at most DrawnProbe.ReadChunk frames per read: drain what is recorded
                    r = self.call(c, "drawn", read=1, timeout_s=60)
                    got[c] += r.get("frames") or []
                    if not r.get("more"):
                        break
                if not r.get("left"):
                    pending.discard(c)
        check(not pending, f"{label}: both copies recorded {frames} frames (still recording: {sorted(pending)})")
        with open(os.path.join(self.out, f"trace-{label}.json"), "w", encoding="utf-8") as f:
            json.dump({"host": got["P1"], "guest": got["P2"]}, f)
        say(f"      {label}: host {len(got['P1'])} frames, guest {len(got['P2'])} frames; host clock {got['P1'][0]['hostMs']:.0f}..{got['P1'][-1]['hostMs']:.0f},"
            f" guest shows {got['P2'][0]['displayMs']:.0f}..{got['P2'][-1]['displayMs']:.0f}")
        return got["P1"], got["P2"]

    def record(self, windows, frames, label):
        host, guest = [], []
        for i in range(windows):
            h, g = self.window(frames, f"{label}{i + 1}")
            host += h
            guest += g
            time.sleep(RECORD_GAP_S)
        return host, guest

    def report(self, label, host, guest):
        m = sm.analyze(host, guest)
        say(f"      {label}:")
        for line in sm.format_report(m).splitlines():
            say("      " + line)
        return m

    def adventure(self, windows, frames):
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=SUNFLOWER, extra=False)
        self.call("P2", "pick", plant=PEASHOOTER, extra=False)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 5)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 20)

        self.step(3)
        until("P2's friend play on", 10, lambda: (None if self.play("P2").get("friendActive") else "off", None))
        self.call("P1", "timescale", value=1.0)
        # Sun for the plants, then peashooters in three rows (P2's own cooldown paces them), so there is something to shoot.
        for row in (2, 1, 3):
            self.call("P1", "set-sun", sun=5000)
            try:
                self.request(PEASHOOTER, row, 1, "Ok", timeout_s=20)
            except Exception as e:  # noqa: BLE001 - a refusal is not what is measured here
                say(f"      (planting at row {row} failed, going on) {e}")
            time.sleep(8.0)
        self.soft("zombies", lambda: until("zombies on the lawn", 90, lambda: (None if (self.call("P1", "lawn").get("zombies") or []) else "none yet", None)))

        self.step(4)
        host, guest = self.record(windows, frames, "lawn")
        m = self.report("Adventure level 2", host, guest)
        self.soft("shot", lambda: self.shots("lawn"))
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        time.sleep(6)
        return m

    def conveyor(self, windows, frames):
        self.step(5)
        self.call("P1", "enter-level", type=0, number=27, timeout_s=60)
        self.wait_level("P2 in the level, mirroring", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 90)
        until("P1 runs", 15, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.call("P1", "waiting")))
        self.call("P1", "timescale", value=1.0)
        until("a card on the belt", 40, lambda: (None if len(self.call("P1", "belt").get("cards") or []) >= 1 else "none", None))

        self.step(6)
        self.soft("shot", lambda: self.shots("belt-filling"))
        moving_h, moving_g = self.record(windows, frames, "belt-moving")
        self.soft("shot", lambda: self.shots("belt-moving"))
        # Let the belt fill and stop (the game's own limit), then record it at rest.
        last, still, end = -1, 0, time.monotonic() + 120
        while time.monotonic() < end and still < 8:
            time.sleep(1.0)
            n = len(self.call("P1", "belt").get("cards") or [])
            still = still + 1 if n == last else 0
            last = n
        say(f"      belt full or settled at {last} cards")
        rest_h, rest_g = self.record(max(1, windows // 2), frames, "belt-rest")
        host, guest = moving_h + rest_h, moving_g + rest_g
        self.soft("shot", lambda: self.shots("belt-full"))
        for c in COPIES:   # how each copy draws its belt cards, for comparing host and friend
            self.soft("inspect", lambda c=c: json.dump(self.call(c, "belt-inspect"), open(os.path.join(self.out, f"belt-inspect-{c}.json"), "w", encoding="utf-8"), indent=1))
            self.soft("dump", lambda c=c: self.call(c, "dump-ui", path=os.path.abspath(os.path.join(self.out, f"ui-{c}.json"))))
        m = self.report("conveyor 27", host, guest)
        return m

    def run(self, min_free_gb, allow_others, args):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        result = {}
        if not args.skip_adventure:
            result["adventure"] = self.adventure(args.windows, args.frames)
        elif not args.skip_conveyor:
            self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
            self.join("P2")
            self.wait_session("P1 and P2 in one session", COPIES, 10)
            self.call("P1", "lobby-close")
        if not args.skip_conveyor:
            result["conveyor"] = self.conveyor(args.windows, args.frames)
        self.step(7)
        path = os.path.join(self.out, "metrics.json")
        with open(path, "w", encoding="utf-8") as f:
            json.dump(result, f, indent=1)
        say(f"      metrics written to {path}")
        problems = []
        if args.assert_belt and "conveyor" in result:
            problems = sm.belt_problems(result["conveyor"])
            for p in problems:
                say("      BELT: " + p)
        if args.assert_anim:
            anim = sm.anim_problems(result["adventure"]) if "adventure" in result else ["no Adventure lawn was recorded (--skip-adventure): nothing was compared"]
            for p in anim:
                say("      ANIM: " + p)
            problems += anim
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)
        if problems:
            raise Failure("sync assertions failed: " + "; ".join(problems))


def main(argv=None):
    ap = argparse.ArgumentParser(description="Real-sync measurement: guest's drawn frames against the host's (2 real copies).")
    ap.add_argument("--assert-belt", action="store_true", help="fail when the belt's p95 |dx| is over 2 or the belt order differs")
    ap.add_argument("--assert-anim", action="store_true", help="fail when plant/zombie/mower animation phase p95 is over 0.04 cycles or bullet position p95 over 0.1 units")
    ap.add_argument("--windows", type=int, default=4, help="recording windows per level (default 4)")
    ap.add_argument("--frames", type=int, default=240, help="frames per window (default 240, at most 600)")
    ap.add_argument("--skip-adventure", action="store_true")
    ap.add_argument("--skip-conveyor", action="store_true")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--out-dir")
    args = ap.parse_args(argv)
    args.frames = max(1, min(600, args.frames))
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "syncmeasure-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say(f"REFUSED: {base.DIRTY_FLAG} exists; run launch.ps1 -Kill and owner-save.ps1 -Compare first.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Measure(out_dir).run(args.min_free_gb, args.allow_others, args)
            finished = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SYNC MEASURE PASSED" if finished and clean else "SYNC MEASURE FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
