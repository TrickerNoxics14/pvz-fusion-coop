"""Six REAL copies of the game (P1 host, P2..P6 friends), one level, everyone plants, with performance numbers.

  py -I tools/bot/scenarios/six_real.py [--allow-others] [--min-free-gb N] [--play-s 90]

Needs copies P1..P6 in the test root (launch.ps1 accepts P1..P6) and about 5.7 GB of Windows commit memory per copy.
Level 2 (adventure): six in the lobby, the 14 slots split six ways, every friend plants by clicking, the host plants, the level
runs --play-s seconds while this script samples every copy: frame rate (the mod's smoothed fps), how long the bot's status
answer takes (a freeze shows there), the game's private memory and working set, and the system's commit charge. The PERF
lines of the copies' logs (worst frame, round trip, traffic) are summed up at the end. Results go to <run>/perf.json.
"""
import argparse
import datetime
import json
import os
import re
import signal
import subprocess
import sys
import threading
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import six_players as six  # noqa: E402

play, mir, lvl, base = six.play, six.mir, six.lvl, six.base
say, check, until, Failure = base.say, base.check, base.until, base.Failure
SIX = ["P1", "P2", "P3", "P4", "P5", "P6"]
NAMES6 = {"P1": "Alice", "P2": "Bob", "P3": "Carol", "P4": "Dave", "P5": "Erin", "P6": "Finn"}
base.COPIES[:] = SIX                       # the same list object every scenario module shares
base.NAMES.update(NAMES6)
base.STEPS = {1: "launch six copies", 2: "six in the lobby, into level 2", 3: "everyone plants and the level runs, sampled", 4: "results", 5: "leave"}

_PS_SAMPLE = r"""
$procs = Get-CimInstance Win32_Process -Filter "Name='PlantsVsZombiesRH.exe'"
$os = Get-CimInstance Win32_OperatingSystem
$out = @{}
foreach ($p in $procs) {
  $path = $p.ExecutablePath; if (-not $path) { continue }
  if ($path -match '\\(P[1-6])\\') { $gp = Get-Process -Id $p.ProcessId -ErrorAction SilentlyContinue
    if ($gp) { $out[$matches[1]] = @{ ws = [int]($gp.WorkingSet64/1MB); priv = [int]($gp.PrivateMemorySize64/1MB); cpu = [math]::Round($gp.CPU,1); threads = $gp.Threads.Count } } }
}
$out['_sys'] = @{ commitUsedMB = [int](($os.TotalVirtualMemorySize - $os.FreeVirtualMemory)/1024); commitLimitMB = [int]($os.TotalVirtualMemorySize/1024); freeRamMB = [int]($os.FreePhysicalMemory/1024) }
$out | ConvertTo-Json -Compress -Depth 4
"""


def sample_system():
    r = subprocess.run(["pwsh", "-NoProfile", "-Command", _PS_SAMPLE], capture_output=True, text=True, timeout=60)
    try:
        return json.loads(r.stdout)
    except ValueError:
        return {}


class SixReal(six.Six):
    def six(self, min_free_gb, allow_others):
        self.bots_extra = []
        self.samples = {c: [] for c in SIX}
        self.sys_samples = []
        self.n_shot = 0
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(SIX)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb is not None else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, 1500, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.build_hash = self.bots["P1"].status().get("buildHash")
        self.sys_samples.append(("after launch", sample_system()))

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        for c in SIX[1:]:
            time.sleep(0.5)
            self.join(c)
        until("six players", 20, lambda: (lambda st: (None if len(st) == 6 else str(st), st))(mir.util.players_of(self.bots["P1"].status()) or []))
        self.call("P1", "lobby-open")
        time.sleep(1.5)
        self.soft("lobby shot", lambda: self.shots("lobby"))
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=2, timeout_s=90)
        for c in SIX[1:]:
            self.wait_level(f"{c} on the card screen", c, lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 90)
        for i, c in enumerate(SIX):
            self.call(c, "pick", plant=i % 5, extra=False)
        time.sleep(2.0)
        self.soft("cards shot", lambda: self.shots("cards"))
        for c in SIX[1:]:
            self.call(c, "start")
        self.wait_level("everyone ready", "P1", lambda v: len(v.get("players") or []) == 6 and all(p["ready"] for p in v.get("players") if p["id"] != 0), 30)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda v: v.get("gameStatus") == "InGame", 60)
        for c in SIX[1:]:
            self.wait_level(f"{c} mirrors", c, lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 60)
        self.sys_samples.append(("level started", sample_system()))

        self.step(3)
        self.call("P1", "set-sun", sun=5000)
        self.play_and_sample(self.play_s)
        self.sys_samples.append(("after play", sample_system()))

        self.step(4)
        self.results()

        self.step(5)
        self.soft("to menu", lambda: self.call("P1", "to-menu", timeout_s=60))
        self.assert_isolated(SIX)

    # -- the load: every friend plants in its own column, the host in column 1, until the time is up --
    def play_and_sample(self, seconds):
        stop = threading.Event()
        t = threading.Thread(target=self.sampler, args=(stop,), daemon=True)
        t.start()
        end = time.time() + seconds
        col = {c: 8 - i for i, c in enumerate(SIX[1:])}           # friends: columns 8, 7, 6, 5, 4
        rows = {c: 0 for c in SIX}
        planted = {c: 0 for c in SIX}
        shot_at = time.time() + seconds / 2
        shot = False
        while time.time() < end:
            for c in SIX[1:]:
                try:
                    cards = [k for k in self.call(c, "bank").get("cards") or [] if k]
                    ready = [k for k in cards if k["cd"] >= k["fullCd"]]
                    if not ready:
                        continue
                    k = ready[0]
                    r = rows[c] % 5
                    self.click(c, k["x"], k["y"], wait=0.3)
                    self.click(c, play.COL_X(col[c]), play.ROW_Y(r), wait=0.4)
                    rows[c] += 1
                    planted[c] += 1
                except Exception as e:  # noqa: BLE001
                    self.samples[c].append({"t": time.time(), "error": str(e)[:120]})
            if not shot and time.time() >= shot_at:
                shot = True
                self.soft("mid shot", lambda: self.shots("playing"))
            time.sleep(0.5)
        stop.set()
        t.join(timeout=15)
        self.clicks = planted
        self.soft("end shot", lambda: self.shots("end"))

    def sampler(self, stop):
        while not stop.is_set():
            t0 = time.time()
            for c in SIX:
                try:
                    a = time.time()
                    st = self.bots[c].status()
                    self.samples[c].append({"t": a, "fps": st.get("fps"), "status_s": round(time.time() - a, 3)})
                except Exception as e:  # noqa: BLE001
                    self.samples[c].append({"t": time.time(), "error": str(e)[:120]})
            try:
                self.sys_samples.append(("play", sample_system()))
            except Exception:  # noqa: BLE001
                pass
            stop.wait(max(0.0, 3.0 - (time.time() - t0)))

    def results(self):
        plants = {c: sorted((p["type"], p["row"], p["col"]) for p in self.call(c, "play").get("plants") or []) for c in SIX}
        host = plants["P1"]
        say(f"      plants: " + ", ".join(f"{c} {len(v)}" for c, v in plants.items()))
        check(len(host) > 6, f"the host's lawn has plants from everyone ({len(host)})")
        for c in SIX[1:]:
            check(plants[c] == host, f"{c}'s lawn equals the host's ({len(plants[c])} vs {len(host)})")
        for c in SIX[1:]:
            m = self.level(c).get("mirror") or {}
            check(not m.get("mismatchesSent") and not m.get("failedCreates"), f"{c}: no sync mismatch, nothing failed to build ({m.get('mismatchesSent')}, {m.get('failedCreates')})")
        out = {"copies": {}, "system": [], "clicks": getattr(self, "clicks", {})}
        say()
        say("      copy  fps avg / min   status slowest   n")
        for c in SIX:
            ok = [s for s in self.samples[c] if "fps" in s and s["fps"] is not None]
            fps = [s["fps"] for s in ok]
            slow = max([s["status_s"] for s in ok] or [0])
            errs = len([s for s in self.samples[c] if "error" in s])
            row = {"fps_avg": round(sum(fps) / len(fps), 1) if fps else None, "fps_min": min(fps) if fps else None, "status_slowest_s": slow, "samples": len(ok), "errors": errs}
            out["copies"][c] = row
            say(f"      {c}    {row['fps_avg']} / {row['fps_min']}        {slow:.2f} s          {len(ok)}" + (f"   ({errs} errors)" if errs else ""))
        for label, s in self.sys_samples:
            out["system"].append({"when": label, **{k: v for k, v in s.items()}})
        peak = {}
        for label, s in self.sys_samples:
            for c in SIX:
                if c in s:
                    d = peak.setdefault(c, {"ws": 0, "priv": 0})
                    d["ws"] = max(d["ws"], s[c]["ws"]); d["priv"] = max(d["priv"], s[c]["priv"])
        out["peak_mb"] = peak
        sysmax = max([s["_sys"]["commitUsedMB"] for _, s in self.sys_samples if "_sys" in s] or [0])
        lim = max([s["_sys"]["commitLimitMB"] for _, s in self.sys_samples if "_sys" in s] or [0])
        minram = min([s["_sys"]["freeRamMB"] for _, s in self.sys_samples if "_sys" in s] or [0])
        out["commit_peak_mb"], out["commit_limit_mb"], out["free_ram_min_mb"] = sysmax, lim, minram
        say(f"      peak private/working set MB: " + ", ".join(f"{c} {d['priv']}/{d['ws']}" for c, d in peak.items()))
        say(f"      system commit peak {sysmax} MB of {lim} MB; least free RAM {minram} MB")
        out["perf_log"] = self.perf_log_summary()
        with open(os.path.join(self.out, "perf.json"), "w", encoding="utf-8") as f:
            json.dump(out, f, indent=1)
        say(f"      perf.json written in {self.out}")
        for c in SIX:
            row = out["copies"][c]
            check(row["fps_min"] is None or row["fps_min"] > 5, f"{c} never fell under 5 fps (min {row['fps_min']})")

    def perf_log_summary(self):
        res = {}
        for c in SIX:
            folder = os.path.join(base.ROOT, c, "UserData", "FusionMP", "logs")
            files = sorted([os.path.join(folder, f) for f in os.listdir(folder) if f.endswith(".jsonl") or f.endswith(".log")], key=os.path.getmtime)
            worst, rtts, ins, outs, n = [], [], [], [], 0
            if files:
                with open(files[-1], encoding="utf-8", errors="replace") as f:
                    for line in f:
                        m = re.search(r"rtt=(-?\d+) fps=([\d.]+) worstFrameMs=(\d+) in=(\d+)B/s out=(\d+)B/s", line)
                        if m and float(m.group(2)) < 1000:
                            rtts.append(int(m.group(1))); worst.append(int(m.group(3))); ins.append(int(m.group(4))); outs.append(int(m.group(5))); n += 1
            res[c] = {"lines": n, "worstFrameMs_max": max(worst or [0]), "rtt_max": max(rtts or [0]), "in_Bps_max": max(ins or [0]), "out_Bps_max": max(outs or [0])}
            say(f"      {c} log: {n} PERF lines, worst frame {res[c]['worstFrameMs_max']} ms, rtt max {res[c]['rtt_max']}, in max {res[c]['in_Bps_max']} B/s, out max {res[c]['out_Bps_max']} B/s")
        return res

    def shots(self, label):
        self.n_shot += 1
        folder = os.path.join(self.out, f"{self.n_shot:02d}-{label}")
        os.makedirs(folder, exist_ok=True)
        paths = []
        for c in SIX:
            p = os.path.join(folder, c + ".png")
            self.bots[c].call("screenshot", path=p)
            paths.append(p)
        grid = os.path.join(self.out, f"grid-{self.n_shot:02d}-{label}.png")
        code, _ = base.run_tool(base.pwsh(base.COMBINE, "-Inputs", ",".join(paths), "-Out", grid), 120, "combine-" + label, self.out)
        check(code == 0 and os.path.isfile(grid), f"combined screenshot written: {grid}")


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float, default=1.0)
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--play-s", type=float, default=90.0)
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "six-real-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before, test = False, False, None, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, SIX)
            test = SixReal(out_dir)
            test.play_s = args.play_s
            test.six(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SIX REAL RUN PASSED" if finished and clean else "SIX REAL RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
