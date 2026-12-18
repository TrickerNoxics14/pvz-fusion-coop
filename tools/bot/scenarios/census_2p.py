"""Missing effects census (2026-12-10, owner: "Missing effects"). Night level together in batches: P1 (host) plants a batch
of plant types, zombies walk in every few seconds, and both copies count every visible world renderer by name (bot "census")
at the same moments. A name the host draws and the friend never does is an effect the friend misses; the report lists
them per batch and writes census.json. Screenshots of both copies at the same host moments, one burst per batch.

  py -I tools/bot/scenarios/census_2p.py [--allow-others] [--min-free-gb N] [--types 0-47] [--batch 16] [--seconds 25]
"""
import argparse
import datetime
import json
import os
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import effects_2p as fx  # noqa: E402

play, mir, lvl, base = fx.play, fx.mir, fx.lvl, fx.base
COPIES = fx.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
LEVEL_NIGHT = 11
ZOMBIES = (0, 2, 4, 0, 2)   # normal, cone, bucket

base.STEPS = {1: "launch", 2: "host and join", 3: "batches: plant, zombies, census on both", 4: "report"}


def parse_types(text):
    out = []
    for part in text.split(","):
        a, _, b = part.partition("-")
        out += list(range(int(a), int(b) + 1)) if b else [int(a)]
    return out


class Census(fx.Effects):
    types, batch, seconds = list(range(0, 48)), 16, 25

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

        self.step(3)
        if self.types == ["all"]:   # every land plant the game knows
            k = self.call("P1", "plant-kinds", **{"from": 0})
            water = {int(x.split(":")[0]) for x in k["water"] + k["lily"]}
            land = [t for t in k["all"] if t not in water and t >= 0]
            # placeholder numbers (no prefab or no data: magnet box, synergy tags ...) are not plants a player can have
            self.types = [t for t in land if (lambda i: i.get("prefab") and i.get("data"))(self.call("P1", "plant-info", type=t))]
            say(f"      {len(self.types)} land plant types")
        report = []
        for i in range(0, len(self.types), self.batch):
            chunk = self.types[i:i + self.batch]
            try:
                report.append(self.one_batch(i // self.batch + 1, chunk))
            except Exception as ex:   # a plant that ends or breaks the level: note it, the next batch starts fresh
                say(f"      batch {i // self.batch + 1} {chunk} broke: {str(ex)[:200]}")
                report.append({"batch": i // self.batch + 1, "planted": chunk, "error": str(ex)[:300], "missing": {}, "extra": {}, "samples": 0})
            self.soft("to menu", self.to_menu_both)
            with open(os.path.join(self.out, "census.json"), "w", encoding="utf-8") as f:   # after every batch: a long run keeps what it found
                json.dump(report, f, indent=1)

        self.step(4)
        total_missing = {}
        for b in report:
            say(f"      batch {b['batch']} planted {b['planted']}" + (f" ERROR {b['error']}" if b.get("error") else ""))
            for k, v in sorted(b["missing"].items(), key=lambda kv: -kv[1]["host"]):
                say(f"        MISSING on P2: {k}  (host in {v['host']} of {b['samples']} samples, P2 in {v['friend']})")
                total_missing[k] = total_missing.get(k, 0) + 1
            for k, v in sorted(b["extra"].items(), key=lambda kv: -kv[1]["friend"]):
                say(f"        only on P2: {k}  (P2 in {v['friend']} of {b['samples']} samples)")
        say(f"      {len(total_missing)} names drawn on P1 and never on P2; census.json in {self.out}")

    def one_batch(self, n, chunk):
        self.together(LEVEL_NIGHT)
        self.call("P1", "timescale", value=1.0)
        self.call("P1", "set-sun", sun=9999)
        planted = []
        cells = [(r, c) for c in range(0, 6) for r in range(5)]
        for t, (r, c) in zip(chunk, cells):
            try:
                got = self.call("P1", "plant", type=t, row=r, col=c)
                if got.get("type") is not None:
                    planted.append(t)
            except Exception as ex:   # water plants and others that do not go on this lawn
                say(f"      type {t}: not planted ({str(ex)[:80]})")
        say(f"      batch {n}: planted {planted}")
        self.mark(f"census batch {n}: planted {planted}")
        host, friend, samples = {}, {}, 0
        shot_at = time.time() + self.seconds / 2
        shot = False
        end = time.time() + self.seconds
        next_wave = 0.0
        while time.time() < end:
            if time.time() >= next_wave:
                for r, t in enumerate(ZOMBIES):
                    self.soft("zombie", lambda r=r, t=t: self.call("P1", "mirror-test-spawn", kind="zombie", type=t, row=r))
                next_wave = time.time() + 4.0
            if not shot and time.time() >= shot_at:
                shot = True
                self.soft("shots", lambda: self.same_moment_shots(f"batch{n}", count=6, gap_ms=300, lead_ms=500))
            a, b = self.call("P1", "census"), self.call("P2", "census")
            samples += 1
            for k in a["counts"]:
                host[k] = host.get(k, 0) + 1
            for k in b["counts"]:
                friend[k] = friend.get(k, 0) + 1
            time.sleep(0.4)
        def plants(c):
            return sorted((q.get("type"), q.get("row"), q.get("col")) for q in (self.call(c, "lawn").get("plants") or []))
        hp, fp = plants("P1"), plants("P2")
        lawn_missing = [p for p in hp if p not in fp]
        if lawn_missing:
            say(f"      plants on P1 and not on P2: {lawn_missing}")
        missing = {k: {"host": v, "friend": friend.get(k, 0)} for k, v in host.items() if v >= 2 and friend.get(k, 0) == 0}
        extra = {k: {"host": host.get(k, 0), "friend": v} for k, v in friend.items() if v >= 2 and host.get(k, 0) == 0}
        return {"batch": n, "planted": planted, "lawnMissing": lawn_missing, "samples": samples, "missing": missing, "extra": extra, "host": host, "friend": friend}


def main(argv=None):
    import signal
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--types", default="0-47")
    ap.add_argument("--batch", type=int, default=16)
    ap.add_argument("--seconds", type=int, default=25)
    args = ap.parse_args(argv)
    Census.types, Census.batch, Census.seconds = (["all"] if args.types == "all" else parse_types(args.types)), args.batch, args.seconds
    out_dir = os.path.join(base.ROOT, "scenario-runs", "census-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Census(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("CENSUS RUN PASSED" if finished and clean else "CENSUS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
