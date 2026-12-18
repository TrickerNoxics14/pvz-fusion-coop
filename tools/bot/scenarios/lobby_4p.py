"""Milestone 1 end-to-end lobby run with four real copies of the game.

  py -I tools/bot/scenarios/lobby_4p.py [--min-free-gb N] [--out-dir DIR] [--dry-run]

Exit 0 and "SCENARIO OK" only when every check passes, no copy has a failed patch or logged an Error, logmerge finds
no desync and the owner's save is unchanged.
Run it where the owner's real registry is visible (not sandboxed): it takes and compares the owner-save snapshot.
Cleanup (launch.ps1 -Kill, then owner-save.ps1 -Compare) runs in a finally, also after a refused launch or Ctrl+C.
If this process itself is force-killed, run by hand:
  pwsh -NoProfile -File tools/launch.ps1 -Kill
  pwsh -NoProfile -File tools/owner-save.ps1 -Compare
"""
import argparse
import datetime
import json
import os
import signal
import socket
import subprocess
import sys
import threading
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
BOT_DIR = os.path.dirname(HERE)
TOOLS = os.path.dirname(BOT_DIR)
sys.path.insert(0, BOT_DIR)  # python -I does not add the script's folder
import fakepeer  # noqa: E402
import fmp  # noqa: E402
import scenario_util as util  # noqa: E402

LAUNCH = os.path.join(TOOLS, "launch.ps1")
OWNER_SAVE = os.path.join(TOOLS, "owner-save.ps1")
COMBINE = os.path.join(TOOLS, "combine-shots.ps1")
LOGMERGE = os.path.join(TOOLS, "logmerge", "logmerge.py")

ROOT = os.environ.get("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF_MP")
PIDS_FILE = os.path.join(ROOT, "pids.json")
DIRTY_FLAG = os.path.join(ROOT, "registry-dirty.flag")

COPIES = ["P1", "P2", "P3", "P4"]
NAMES = {"P1": "Alice", "P2": "Bob", "P3": "Carol", "P4": "Dave"}
P2_NAME_OTHER_CAPITALS = "bOB"
IP = "127.0.0.1"
PORT = 7777
DEAD_PORT = 7999
PASSWORD = "pw"
WRONG_PASSWORD = "wrong"
DEAD_PORT_PASSWORD = "join-only"  # differs from PASSWORD, so a join that overwrote the host's password would show
DISCLAIMER = "CanvasUp/NoticePauseMenu(Clone)/Image"
MIN_FPS = 30
# status.fps is a smoothed average, so one long freeze barely moves it; a slow status answer shows the freeze.
MAX_STATUS_SECONDS = 1.0

STEPS = {
    1: "snapshot the owner save, launch P1-P4, dismiss the disclaimer, set names, open the lobbies",
    2: f"P1 hosts on {PORT} with password '{PASSWORD}'",
    3: "P2 joins with a wrong password; P2, P3, P4 join; all 4 see the same 4 players within 3 s",
    4: "P3 retries under P2's name in other capitals and is refused (name taken), then rejoins as itself",
    5: "a fake fifth player gets SessionFull; a fake peer sending 64 random bytes is dropped; 4 players stay",
    6: "everyone readies; all 4 see all ready within 2 s",
    7: "P4's process is killed; P1, P2, P3 see 3 players within 6 s",
    8: f"P2 tries to host on {PORT} while P1 hosts (port in use)",
    9: f"P2 joins {IP}:{DEAD_PORT} (nothing listens): unreachable within 5 s, fps stays above {MIN_FPS}, "
       "P2's host port and password stay as they were",
    10: "screenshots of the live copies, kill everything, merge this run's logs, compare the owner save",
}


class Failure(Exception):
    pass


# ---------------------------------------------------------------- output

_log_file = None


def say(text=""):
    line = f"{datetime.datetime.now():%H:%M:%S} {text}"
    print(line, flush=True)
    if _log_file:
        _log_file.write(line + "\n")
        _log_file.flush()


# ---------------------------------------------------------------- child tools

# launch.ps1 at worst, with its defaults: 4 x 180 s bot pipe wait + 3 x 90 s memory settle = 990 s, plus overhead.
LAUNCH_TIMEOUT_S = 1200

def run_tool(args, timeout_s, label, out_dir):
    """Runs a child tool, echoes its output and returns (exit code, output).
    The child gets its own process group so Ctrl+C reaches only this script. Output goes to a file, not a pipe,
    so a process the tool leaves running cannot hold us up. On timeout or interrupt the child is killed before the
    exception leaves, so a half-done launch cannot keep starting copies during cleanup."""
    path = os.path.join(out_dir, label + ".out")
    echoed = 0

    def echo(final=False):
        nonlocal echoed
        with open(path, "rb") as r:
            r.seek(echoed)
            data = r.read()
        end = len(data) if final else data.rfind(b"\n") + 1
        for line in data[:end].decode("utf-8", errors="replace").splitlines():
            say(f"  [{label}] {line}")
        echoed += end

    with open(path, "wb") as out:
        proc = subprocess.Popen(args, stdout=out, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL,
                                creationflags=subprocess.CREATE_NEW_PROCESS_GROUP)
        try:
            end = time.monotonic() + timeout_s
            while proc.poll() is None:
                if time.monotonic() > end:
                    raise Failure(f"{label} did not finish within {timeout_s} s")
                time.sleep(0.2)
                echo()
        finally:
            if proc.poll() is None:
                proc.kill()
                proc.wait(30)
            echo(final=True)
    with open(path, "rb") as r:
        return proc.returncode, r.read().decode("utf-8", errors="replace")


def pwsh(script, *args):
    return ["pwsh", "-NoProfile", "-File", script, *args]


def launch_command(min_free_gb, allow_others=False):
    cmd = pwsh(LAUNCH, "-Copies", ",".join(COPIES))
    if allow_others:
        cmd += ["-AllowOthers"]
    if min_free_gb is not None:
        cmd += ["-MinFreeGB", str(min_free_gb)]
    return cmd


# ---------------------------------------------------------------- bot

class Bot:
    def __init__(self, id):
        self.id = id
        self.copy = fmp.Copy(id)

    def call(self, cmd, timeout_s=30, **args):
        """fmp.Copy.call with a limit: a hung game must fail the run, not hang it (cleanup has to happen)."""
        box = {}

        def work():
            try:
                box["data"] = self.copy.call(cmd, **args)
            except BaseException as e:  # handed to the caller below
                box["error"] = e

        thread = threading.Thread(target=work, daemon=True)
        thread.start()
        end = time.monotonic() + timeout_s
        while thread.is_alive():
            if time.monotonic() > end:
                raise Failure(f"{self.id} {cmd}: no answer within {timeout_s} s (game hung?)")
            thread.join(0.05)
        if "error" in box:
            raise box["error"]
        return box["data"]

    def status(self):
        return self.call("status")


def until(what, timeout_s, probe, since=None):
    """probe() returns (problem or None, value). Succeeds only if a good observation arrives within timeout_s of
    `since` (default: now). Returns (value, seconds)."""
    start = time.monotonic() if since is None else since
    while True:
        problem, value = probe()
        elapsed = time.monotonic() - start
        if problem is None and elapsed <= timeout_s:
            say(f"  ok: {what} ({elapsed:.2f} s, limit {timeout_s} s)")
            return value, elapsed
        if elapsed > timeout_s:
            raise Failure(f"{what}: not within {timeout_s} s; "
                          + (problem if problem else f"true only after {elapsed:.2f} s"))
        time.sleep(0.05)


def check(condition, what):
    if not condition:
        raise Failure("check failed, expected: " + what)
    say(f"  ok: {what}")


# ---------------------------------------------------------------- the run

class Scenario:
    def __init__(self, out_dir):
        self.out = out_dir
        self.bots = {c: Bot(c) for c in COPIES}
        self.live = []
        self.build_hash = ""

    def step(self, n):
        say()
        say(f"--- step {n}: {STEPS[n]}")
        self.mark(f"step {n}: {STEPS[n]}")

    def mark(self, text):
        for c in self.live:
            self.bots[c].call("mark", text=text)

    def statuses(self, copies):
        return {c: self.bots[c].status() for c in copies}

    def wait_session(self, what, copies, timeout_s, ready=False, since=None):
        names = {c: NAMES[c] for c in copies}

        def probe():
            st = self.statuses(copies)
            return util.session_problem(st, names, ready=ready), st

        statuses, _ = until(what, timeout_s, probe, since)
        say(f"      players (id, name, ready): {util.players_of(statuses[copies[0]])}")
        return statuses

    def wait_refused(self, copy, text, timeout_s=10):
        def probe():
            st = self.bots[copy].status()
            if st.get("state") != "Refused":
                return f"{copy} state={st.get('state')}", st
            if util.lobby_status(st) != text:
                return f"{copy} lobby shows {util.lobby_status(st)!r}, expected {text!r}", st
            return None, st

        until(f"{copy} is refused and its lobby shows {text!r}", timeout_s, probe)

    def join(self, copy, password=PASSWORD, port=PORT):
        port = rough_port(port)
        self.bots[copy].call("join", ip=IP, port=port, password=password)
        rough_pc(self.bots[copy], copy)

    def saved_host_fields(self, copy):
        """The lobby's host port and password, read after reopening it so they come from the saved settings."""
        self.bots[copy].call("lobby-close")
        return util.host_fields(self.bots[copy].call("lobby-open"))

    def assert_isolated(self, copies):
        for c in copies:
            fmp.assert_isolated(self.bots[c])
        say(f"  ok: save isolation applied and 0 owner-folder alarms on {', '.join(copies)}")

    def screenshots(self, phase):
        """One picture per live copy with its lobby freshly opened (current fields and player list), plus a grid."""
        folder = os.path.join(self.out, phase)
        os.makedirs(folder, exist_ok=True)
        for c in self.live:
            self.bots[c].call("lobby-close")
            self.bots[c].call("lobby-open")
        time.sleep(1.0)  # the lobby fills its rows on the following frames
        paths = []
        for c in self.live:
            path = os.path.join(folder, c + ".png")
            self.bots[c].call("screenshot", path=path)
            paths.append(path)
        grid = os.path.join(self.out, f"grid-{phase}.png")
        code, _ = run_tool(pwsh(COMBINE, "-Inputs", ",".join(paths), "-Out", grid), 120, "combine-" + phase, self.out)
        check(code == 0 and os.path.isfile(grid), f"combined screenshot written: {grid}")

    def dismiss_disclaimer(self, c):
        """Clicks the start-up disclaimer until it is gone. Cosmetic (screenshots), so absence is only noted."""
        clicked = False
        end = time.monotonic() + 20
        while time.monotonic() < end:
            try:
                self.bots[c].call("click", path=DISCLAIMER)
                clicked = True
            except RuntimeError as e:
                if "no object at" not in str(e):
                    raise
                if clicked:
                    say(f"  ok: {c} disclaimer dismissed")
                    return
            time.sleep(1.0)
        say(f"  NOTE: {c} disclaimer " + ("still there after clicking" if clicked else "never found")
            + "; check its screenshots")

    # -- steps --

    def setup(self):
        self.live = list(COPIES)
        self.assert_isolated(COPIES)
        hashes = {}
        for c in COPIES:
            st = self.bots[c].status()
            hashes[c] = st.get("buildHash") or ""
            failed = st.get("failedPatches")
            check(not failed, f"{c} has no failed patches" + (f" (failed: {failed})" if failed else ""))
        check(all(hashes.values()), "every copy reports a build hash (if not: run tools/deploy.ps1)")
        check(len(set(hashes.values())) == 1, f"all copies have the same build hash {hashes['P1'][:12]}...")
        self.build_hash = hashes["P1"]
        for c in COPIES:
            def probe(c=c):
                st = self.bots[c].status()
                return (None if st.get("menuEntryInstalled") else f"{c} has no main menu yet"), st
            until(f"{c} is on the main menu", 90, probe)
            self.dismiss_disclaimer(c)
        for c in COPIES:
            got = self.bots[c].call("setname", name=NAMES[c]).get("name")
            check(got == NAMES[c], f"{c} is named {NAMES[c]}")
            # Ties this log (its instance tag, which logmerge shows after the player name) to the copy.
            self.bots[c].call("mark", text=f"this log is copy {c}, now named {NAMES[c]}")
            lobby = self.bots[c].call("lobby-open").get("lobby") or {}
            check(lobby.get("open") is True and lobby.get("mode") == "fusion-ui",
                  f"{c} lobby open with the Fusion-styled UI (mode={lobby.get('mode')})")

    def step2(self):
        self.step(2)
        self.bots["P1"].call("host", port=PORT, password=PASSWORD)
        self.wait_session("P1 is hosting alone", ["P1"], 5)

    def step3(self):
        self.step(3)
        self.join("P2", password=WRONG_PASSWORD)
        self.wait_refused("P2", util.text_wrong_password())
        self.wait_session("P1 still has only itself", ["P1"], 2)
        self.bots["P2"].call("leave")
        start = time.monotonic()
        for c in ["P2", "P3", "P4"]:
            self.join(c)
        self.wait_session("all 4 report the same 4 players with ids 0-3", COPIES, 3, since=start)

    def step4(self):
        self.step(4)
        others = ["P1", "P2", "P4"]
        self.bots["P3"].call("leave")
        # The host must have removed P3 first, or the retry would be refused as "session full" instead.
        self.wait_session("the others see P3 gone", others, 5)
        got = self.bots["P3"].call("setname", name=P2_NAME_OTHER_CAPITALS).get("name")
        check(got == P2_NAME_OTHER_CAPITALS, f"P3 is temporarily named {P2_NAME_OTHER_CAPITALS}")
        self.join("P3")
        self.wait_refused("P3", util.text_name_taken(P2_NAME_OTHER_CAPITALS))
        self.wait_session("the others are unaffected", others, 2)
        self.bots["P3"].call("leave")
        self.bots["P3"].call("setname", name=NAMES["P3"])
        self.join("P3")
        self.wait_session("P3 is back: 4 players again", COPIES, 5)

    def step5(self):
        self.step(5)
        fifth = fakepeer.FakePeer(IP, PORT)
        try:
            fifth.send_hello(fakepeer.PROTOCOL, self.build_hash, [], "Eve", PASSWORD)
            kind, _, _, payload = fifth.recv_frame(5.0)
            check(kind == util.MSG_REFUSE, f"the fifth player is answered with Refuse (message type {kind})")
            reason, detail = util.parse_refuse(payload)
            check(reason == util.REASON_SESSION_FULL, f"refusal reason is SessionFull (got {reason}, {detail!r})")
        finally:
            fifth.close()

        garbage = fakepeer.FakePeer(IP, PORT)
        try:
            data = os.urandom(64)
            say(f"      random bytes sent: {data.hex()}")
            start = time.monotonic()
            garbage.send_raw(data)
            # A bad length is dropped at once; a plausible one only by the host's 5 s "no Hello" timeout.
            try:
                frame = garbage.recv_frame(8.0)
                raise Failure(f"the host answered random bytes with a frame: {frame!r}")
            except ConnectionError:
                say(f"  ok: the random-bytes peer was dropped after {time.monotonic() - start:.2f} s")
            except TimeoutError:
                raise Failure("the random-bytes peer was not dropped within 8 s") from None
        finally:
            garbage.close()

        self.wait_session("the 4 players are still connected", COPIES, 2)
        time.sleep(1.5)
        self.wait_session("and still connected 1.5 s later", COPIES, 2)

    def step6(self):
        self.step(6)
        start = time.monotonic()
        for c in COPIES:
            self.bots[c].call("ready", value=True)
        self.wait_session("all 4 see all 4 ready", COPIES, 2, ready=True, since=start)
        self.screenshots("ready")  # extra to the final set: the only moment all four lobbies are full

    def step7(self):
        self.step(7)
        self.assert_isolated(["P4"])
        with open(PIDS_FILE, encoding="utf-8-sig") as f:
            pid, started = util.pick_pid(f.read(), "P4")
        self.live.remove("P4")
        start = time.monotonic()
        exe = util.kill_verified(pid, started, os.path.join(ROOT, "P4"))
        say(f"      killed P4 pid={pid} ({exe})")
        self.wait_session("P1, P2, P3 see 3 players", ["P1", "P2", "P3"], 6, since=start)

    def step8(self):
        self.step(8)
        self.bots["P2"].call("leave")
        self.wait_session("P1 and P3 see P2 gone", ["P1", "P3"], 5)
        expected = "P2 host failed: " + util.text_port_in_use(PORT)
        try:
            self.bots["P2"].call("host", port=PORT, password=PASSWORD)
        except RuntimeError as e:
            check(str(e) == expected, f"P2 cannot host and gets the port-in-use text (got {str(e)!r})")
        else:
            raise Failure(f"P2 hosted on {PORT} although P1 is hosting on it")
        check(self.bots["P2"].status().get("role") == "none", "P2 has no session afterwards")
        self.wait_session("P1's session is unaffected", ["P1", "P3"], 2)

    def step9(self):
        self.step(9)
        check(not something_listens(DEAD_PORT), f"nothing listens on {IP}:{DEAD_PORT}")
        p2 = self.bots["P2"]
        before = self.saved_host_fields("P2")
        time.sleep(1.0)  # the rebuilt lobby settles before fps is measured
        say(f"      P2 fps before the join: {p2.status().get('fps')}")
        text = util.text_unreachable(IP, DEAD_PORT)
        fps, slowest = [], 0.0
        start = time.monotonic()
        self.join("P2", password=DEAD_PORT_PASSWORD, port=DEAD_PORT)

        def probe():
            nonlocal slowest
            asked = time.monotonic()
            st = p2.status()
            slowest = max(slowest, time.monotonic() - asked)
            fps.append(float(st.get("fps") or 0))
            if util.lobby_status(st) != text:
                return f"P2 state={st.get('state')} lobby shows {util.lobby_status(st)!r}", st
            return None, st

        until(f"P2's lobby shows {text!r}", 5, probe, since=start)
        say(f"      fps during the wait: min {min(fps)}, max {max(fps)}, {len(fps)} samples; "
            f"slowest status answer {slowest:.2f} s")
        check(min(fps) > MIN_FPS, f"status.fps stayed above {MIN_FPS}")
        check(slowest <= MAX_STATUS_SECONDS, f"the game never stalled longer than {MAX_STATUS_SECONDS} s")
        after = self.saved_host_fields("P2")
        check(after == before, f"P2's host port and password are as before the join (port {before[0]} -> {after[0]}, "
                               f"password {'unchanged' if after[1] == before[1] else 'CHANGED'})")

    def step10_screenshots(self):
        self.step(10)
        self.assert_isolated(self.live)
        self.screenshots("final")
        self.mark("scenario checks passed")
        time.sleep(0.5)  # the mod flushes its log every 200 ms; -Kill is a hard stop

    def run(self, min_free_gb, allow_others=False):
        say()
        say(f"--- step 1: {STEPS[1]}")
        code, _ = run_tool(launch_command(min_free_gb, allow_others), LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code}); see its output above")
        self.setup()
        self.step2()
        self.step3()
        self.step4()
        self.step5()
        self.step6()
        self.step7()
        self.step8()
        self.step9()
        self.step10_screenshots()


def something_listens(port):
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.settimeout(5.0)
        return s.connect_ex((IP, port)) == 0


# ---------------------------------------------------------------- cleanup

# Error lines a scenario causes on purpose (its own planted fault), by their start; every other error still fails the run.
EXPECTED_ERRORS = []


def merge_logs(before, out_dir):
    """logmerge over the .jsonl files this run wrote. Returns a list of problems."""
    files = util.new_logs(before, util.snapshot_logs(ROOT, COPIES))
    if not files:
        return ["logmerge not run: this run wrote no .jsonl log files"]
    problems = []
    missing = util.copies_without_logs(ROOT, COPIES, files)
    if missing:
        problems.append(f"no new log from {', '.join(missing)}")
    say(f"  {len(files)} log files from this run:")
    for f in files:
        say(f"    {f}")
    merged = os.path.join(out_dir, "merged.txt")
    code, _ = run_tool([sys.executable, "-I", LOGMERGE, *files, "-o", merged, "--around", "20"],
                       120, "logmerge", out_dir)
    if code != 0:
        problems.append(f"logmerge exit {code}" + (" (desync marker found)" if code == 2 else ""))
    else:
        say(f"  ok: logmerge exit 0 -> {merged}")
    errors = []
    for path in files:
        with open(path, encoding="utf-8", errors="replace") as f:
            for line in f:
                try:
                    entry = json.loads(line)
                    if entry.get("lvl") == "Error" and not str(entry.get("msg", "")).startswith(tuple(EXPECTED_ERRORS)):
                        errors.append(f"{os.path.relpath(path, ROOT)}: {entry.get('msg', '')[:200]}")
                except (ValueError, AttributeError):
                    pass
    if errors:
        say(f"  {len(errors)} Error-level log entries. First 10:")
        for e in errors[:10]:
            say("    " + e)
        problems.append(f"{len(errors)} Error-level log entries in this run's logs; any error fails the run")
    return problems


# Rough conditions for any scenario (2026-12-10), off unless asked:
#   FUSIONMP_BADNET=home|far|wifi|awful   friends join through a relay (tools/bot/badnet.py) that adds that line's delay,
#                                         jitter, lag spikes and bandwidth cap; the host stays on its own port.
#   FUSIONMP_LOWEND=fps,hitchMs,hitchEveryMs,cores   every joining copy runs as a weak PC (bot op "lowend").
_relays = {}


def rough_port(port):
    name = os.environ.get("FUSIONMP_BADNET", "").strip()
    if not name or name == "none":
        return port
    import badnet
    if port not in _relays:
        _relays[port] = badnet.Relay(port + 100, port, name).start()
        p = _relays[port].profile
        say(f"  [badnet] friends join through 127.0.0.1:{port + 100} -> {port}: '{name}' (one way {p.delay_ms:.0f} +- "
            f"{p.jitter_ms:.0f} ms, spike {p.spike_ms:.0f} ms every ~{p.spike_every_s:.0f} s, cap {p.kbps or 'none'} kbps)")
    return port + 100


def rough_pc(bot, copy):
    spec = os.environ.get("FUSIONMP_LOWEND", "").strip()
    if not spec:
        return
    fps, hitch, every, cores = (int(x) for x in spec.split(","))
    r = bot.call("lowend", fps=fps, hitchMs=hitch, hitchEveryMs=every, cores=cores)
    say(f"  [lowend] {copy} runs as a weak PC: {r}")


def rough_stats():
    return {port: dict(r.stats) for port, r in _relays.items()}


def cleanup(logs_before, out_dir):
    """Kill, merge logs, compare the owner save. Every part runs even if an earlier one fails. True if all passed."""
    say()
    say("--- cleanup: kill, merge logs, compare the owner save")
    problems = []

    def kill():
        code, _ = run_tool(pwsh(LAUNCH, "-Kill"), 300, "kill", out_dir)
        return [] if code == 0 else [f"launch.ps1 -Kill failed (exit {code}): copies or the registry may need attention"]

    def merge():
        return [] if logs_before is None else merge_logs(logs_before, out_dir)

    def compare():
        code, output = run_tool(pwsh(OWNER_SAVE, "-Compare"), 120, "owner-compare", out_dir)
        if util.owner_save_unchanged(code, output):
            return []
        return [f"OWNER SAVE NOT CONFIRMED UNCHANGED (exit {code}). Do not run the scenario again before this is "
                "resolved: the next -Snapshot would take the changed state as the baseline"]

    for part in (kill, merge, compare):
        try:
            problems += part()
        except BaseException as e:  # the later parts must still run
            problems.append(f"{part.__name__} raised {type(e).__name__}: {e}")
    for p in problems:
        say("CLEANUP PROBLEM: " + p)
    return not problems


# ---------------------------------------------------------------- entry

def dry_run(args, out_dir):
    tools = [LAUNCH, OWNER_SAVE, COMBINE, LOGMERGE]
    missing = [t for t in tools if not os.path.isfile(t)]
    for t in tools:
        say(("MISSING " if t in missing else "found   ") + t)
    say("DRY RUN: nothing is launched, no registry or save is touched. Planned:")
    say("  " + " ".join(pwsh(OWNER_SAVE, "-Snapshot")))
    say("  " + " ".join(launch_command(args.min_free_gb)))
    for n, title in STEPS.items():
        say(f"  step {n}: {title}")
    say("  always, even after a failure: " + " ".join(pwsh(LAUNCH, "-Kill")) + " ; logmerge ; "
        + " ".join(pwsh(OWNER_SAVE, "-Compare")))
    say(f"  output folder: {out_dir}")
    return 1 if missing else 0


def _interrupt(signum, frame):
    raise KeyboardInterrupt


def _signals():
    return [s for s in (signal.SIGINT, signal.SIGTERM, getattr(signal, "SIGBREAK", None)) if s is not None]


def main(argv=None):
    global _log_file
    ap = argparse.ArgumentParser(description="Milestone 1 end-to-end lobby scenario (4 real copies).")
    ap.add_argument("--min-free-gb", type=float, help="passed to launch.ps1 -MinFreeGB (its default is 13)")
    ap.add_argument("--out-dir", help="screenshots, merged log and transcript (default: a new folder under the test root)")
    ap.add_argument("--dry-run", action="store_true", help="check the tools and print the plan; launch nothing")
    ap.add_argument("--allow-others", action="store_true", help="pass -AllowOthers to launch.ps1 (only with the owner's say; the memory gate still applies)")
    args = ap.parse_args(argv)
    if args.min_free_gb is not None and not args.min_free_gb > 0:
        ap.error("--min-free-gb must be positive")
    out_dir = os.path.abspath(args.out_dir or os.path.join(
        ROOT, "scenario-runs", datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if "," in out_dir:
        ap.error("--out-dir must not contain a comma (combine-shots.ps1 splits its inputs on commas)")
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if args.dry_run:
        return dry_run(args, out_dir)

    # Refusals with no side effects at all.
    missing = [t for t in (LAUNCH, OWNER_SAVE, COMBINE, LOGMERGE) if not os.path.isfile(t)]
    if missing:
        say(f"REFUSED: missing tools: {missing}")
        return 2
    if os.path.exists(DIRTY_FLAG):
        say(f"REFUSED: {DIRTY_FLAG} exists, an earlier test session was not cleaned up. Run "
            "'pwsh -NoProfile -File tools/launch.ps1 -Kill' and 'tools/owner-save.ps1 -Compare' first.")
        return 2
    if something_listens(PORT):
        say(f"REFUSED: something already listens on {IP}:{PORT}")
        return 2

    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, _interrupt) for s in _signals()}
    passed, clean, snapshot_taken, logs_before = False, False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        _log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = run_tool(pwsh(OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            snapshot_taken = True
            logs_before = util.snapshot_logs(ROOT, COPIES)
            Scenario(out_dir).run(args.min_free_gb, args.allow_others)
            passed = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:
            say(f"FAIL: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)  # a second Ctrl+C must not stop the cleanup
            if snapshot_taken:
                clean = cleanup(logs_before, out_dir)
            say()
            say(f"output folder: {out_dir}")
            say("SCENARIO OK" if passed and clean else "SCENARIO FAILED")
            for s, old in handlers.items():
                signal.signal(s, old)
            _log_file = None
    return 0 if passed and clean else 1


if __name__ == "__main__":
    sys.exit(main())
