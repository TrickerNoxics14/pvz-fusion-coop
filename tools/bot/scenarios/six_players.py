"""Six players: P1 (host) and P2 are real copies; Carol, Dave, Erin and Finn are scripted (fakepeer.LevelBot).
Level 2: six in the lobby, 14 slots split six ways, everyone plants, one drops and the host goes on.

  py -I tools/bot/scenarios/six_players.py [--allow-others] [--min-free-gb N]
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
import fakepeer  # noqa: E402
import four_players as four  # noqa: E402

play, mir, lvl, base = four.play, four.mir, four.lvl, four.base
COPIES = four.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
SCRIPTED = [("Carol", 3), ("Dave", 6), ("Erin", 4), ("Finn", 5)]


class Six(four.Four):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def six(self, min_free_gb, allow_others):
        self.bots_extra = []
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.build_hash = self.bots["P1"].status().get("buildHash")

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        friends = []
        for name, plant in SCRIPTED:
            time.sleep(0.5)
            friends.append(self.bot(name, [plant]))
        until("six players", 12, lambda: (lambda st: (None if len(st) == 6 else str(st), st))(mir.util.players_of(self.bots["P1"].status()) or []))
        self.call("P1", "lobby-open")
        time.sleep(1.5)
        self.soft("shot", lambda: self.shots("lobby"))
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P1", "pick", plant=1, extra=False)
        self.call("P2", "pick", plant=0, extra=False)
        until("the scripted four are in the level", 12, lambda: (None if all(f.level_seq for f in friends) else "waiting", None))
        time.sleep(1.5)
        shares = friends[0].shares
        say(f"      shares {shares}")
        check(len(shares) == 6 and sorted(shares.values(), reverse=True) == [3, 3, 2, 2, 2, 2], f"14 slots split six ways ({shares})")
        self.soft("shot", lambda: self.shots("cards"))
        self.call("P2", "start")
        self.wait_level("everyone ready", "P1", lambda v: len(v.get("players") or []) == 6 and all(p["ready"] for p in v.get("players") if p["id"] != 0), 12)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda v: v.get("gameStatus") == "InGame", 25)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 25)
        until("the scripted four started", 8, lambda: (None if all(f.started for f in friends) else "waiting", None))
        banks = self.call("P1", "play").get("banks") or {}
        check(sorted(banks) == ["1", "2", "3", "4", "5"], f"the host has packets for all five friends ({sorted(banks)})")

        self.step(3)
        self.call("P1", "set-sun", sun=3000)
        for i, (f, (name, plant)) in enumerate(zip(friends, SCRIPTED)):
            r = f.request(fakepeer.PLANT, plant, row=i, col=3)
            check(self.reply(f, r) == "Ok", f"{name}'s planting accepted ({f.replies})")
        self.request(0, 4, 2, "Ok")
        time.sleep(1.0)
        owners = sorted({p[3] for p in self.plants("P1")})
        check(set(owners) >= {1, 2, 3, 4, 5}, f"plants carry all five friends ({owners})")
        a = sorted(p[:3] for p in self.plants("P1"))
        b = sorted(p[:3] for p in self.plants("P2"))
        check(a == b, f"P1 and P2 have the same plants (P1 {a}, P2 {b})")
        self.soft("shot", lambda: self.shots("planted"))
        if hasattr(self, "extra"):   # a scenario built on this one (six_effects) adds its steps here, all six still in
            self.extra(friends)

        self.step(4)
        friends[-1].drop()
        until("P1 waits for Finn", 10, lambda: (lambda w: (None if w["for"] == ["Finn"] else str(w), w))(self.call("P1", "waiting")))
        self.call("P1", "continue-without")
        until("P1 runs again", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.call("P1", "waiting")))
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), "no sync mismatch")

        self.step(5)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None, cls=None, steps=None, prefix="six-", label="SIX"):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    base.STEPS = steps or {1: "launch", 2: "six players into level 2", 3: "everyone plants", 4: "one drops, continue", 5: "leave"}
    out_dir = os.path.join(base.ROOT, "scenario-runs", prefix + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    test = None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            test = (cls or Six)(out_dir)
            test.six(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            if test:
                test.stop_extra()
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say(f"{label} RUN PASSED" if finished and clean else f"{label} RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
