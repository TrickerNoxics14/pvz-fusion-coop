"""Stage 3g: "I, Zombie" together. P1 (host) enters challenge 163 with P2 in the session; P2 comes in and sends zombies
with its own card clicks; both lawns must show them.

  py -I tools/bot/scenarios/iz_2p.py [--allow-others] [--min-free-gb N]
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
say, check, until, Failure = base.say, base.check, base.until, base.Failure
COL_X, ROW_Y = play.COL_X, play.ROW_Y
base.STEPS = {1: "launch", 2: "I, Zombie together", 3: "friend sends zombies", 4: "leave"}
LEVEL = 163


class IZ(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def zombies(self, c):
        return [z for z in self.call(c, "lawn").get("zombies") or [] if z.get("status") != "Dying" and (z.get("health") or 0) > 0]

    def cards(self, c):
        return [k for k in self.call(c, "bank").get("cards") or [] if k]

    def iz(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=1, number=LEVEL, timeout_s=60)
        self.wait_level("P2 in the level, mirroring", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 60)
        until("P2 has zombie cards", 10, lambda: (None if self.cards("P2") else "none", None))
        c1 = [(k["zombie"], k["cost"]) for k in self.cards("P1")]
        c2 = [(k["zombie"], k["cost"]) for k in self.cards("P2")]
        check(c1 == c2 and c2, f"the same zombie cards on both ({c1} / {c2})")
        say(f"      host packets for P2: {self.call('P1', 'play').get('banks')}")
        self.soft("shot", lambda: self.shots("start"))

        self.step(3)
        sent_rows = []
        for i, row in enumerate((1, 3, 2)):
            k = self.cards("P2")[i % len(c2)]
            until(f"card {k['zombie']} ready", 20, lambda k=k: (None if next(q for q in self.cards("P2") if q["zombie"] == k["zombie"])["cd"] >= k["fullCd"] else "cooling", None))
            n1, n0 = len(self.zombies("P1")), self.reply_count()
            check(self.call("P2", "play-zombie", type=k["zombie"], row=row).get("sent") is True, f"P2 sent zombie {k['zombie']} for row {row}")
            until("P2's zombie reply", 8, lambda: (None if self.reply_count() > n0 else "none", None))
            until(f"the zombie on the host in row {row}", 5, lambda: (None if any(z.get("row") == row for z in self.zombies("P1")) else f"{[(z.get('type'), z.get('row')) for z in self.zombies('P1')]}", None))
            check(len(self.zombies("P1")) >= n1, "the host has a new zombie")
            sent_rows.append(row)
        p = self.play("P2")
        check((p.get("replies") or {}).get("Ok", 0) >= 3, f"the host accepted P2's zombies ({p.get('replies')})")
        time.sleep(1.0)
        a = sorted((z.get("type"), z.get("row")) for z in self.zombies("P1"))
        b = sorted((z.get("type"), z.get("row")) for z in self.zombies("P2"))
        check(a == b, f"both lawns have the same zombies (P1 {a}, P2 {b})")
        self.soft("shot", lambda: self.shots("zombies"))

        self.step(4)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "iz2p-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            IZ(out_dir).iz(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("IZ RUN PASSED" if finished and clean else "IZ RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
