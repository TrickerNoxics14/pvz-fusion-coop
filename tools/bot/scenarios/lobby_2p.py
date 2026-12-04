"""Lobby end-to-end run with two real copies (P1 hosts as Alice, P2 joins as Bob) and two scripted friends (Carol, Dave).

  py -I tools/bot/scenarios/lobby_2p.py [--min-free-gb N] [--out-dir DIR] [--dry-run] [--allow-others]

The same checks as lobby_4p.py (owner choice 2026-12-02, "option 1": four real copies need more memory than this PC has),
with Carol and Dave as network bots instead of game copies P3 and P4; "P4 killed" becomes "Dave's connection drops
without a Bye". Exit 0 and "SCENARIO OK" only when every check passes, no copy has a failed patch or logged an Error,
and the owner's save is unchanged. Cleanup (launch.ps1 -Kill, log merge, owner-save.ps1 -Compare) always runs.
"""
import argparse
import datetime
import os
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
BOT_DIR = os.path.dirname(HERE)
sys.path.insert(0, BOT_DIR)
sys.path.insert(0, HERE)
import fakepeer  # noqa: E402
import scenario_util as util  # noqa: E402
import lobby_4p as base  # noqa: E402

COPIES = ["P1", "P2"]
base.COPIES = COPIES
NAMES = {"P1": "Alice", "P2": "Bob"}
FRIENDS = ["Carol", "Dave"]
IP, PORT, PASSWORD = base.IP, base.PORT, base.PASSWORD
say, check, until, Failure = base.say, base.check, base.until, base.Failure

STEPS = {
    1: "snapshot the owner save, launch P1 and P2, dismiss the disclaimer, set names, open the lobbies",
    2: f"P1 hosts on {PORT} with password '{PASSWORD}'",
    3: "P2 joins with a wrong password; then P2 and the scripted friends Carol and Dave join; P1 and P2 see the same 4 players within 3 s",
    4: "a scripted friend under Bob's name in other capitals is refused (name taken); the 4 stay",
    5: "a fake fifth player gets SessionFull; a fake peer sending 64 random bytes is dropped; 4 players stay",
    6: "everyone readies; P1 and P2 see all 4 ready within 2 s",
    7: "Dave's connection drops without a Bye; P1 and P2 see 3 players within 6 s",
    8: f"P2 tries to host on {PORT} while P1 hosts (port in use)",
    9: f"P2 joins {IP}:{base.DEAD_PORT} (nothing listens): unreachable within 5 s, fps stays above {base.MIN_FPS}, "
       "P2's host port and password stay as they were",
    10: "screenshots of the live copies, kill everything, merge this run's logs, compare the owner save",
}
base.STEPS = STEPS


class Scenario(base.Scenario):
    def __init__(self, out_dir):
        super().__init__(out_dir)
        self.bots = {c: base.Bot(c) for c in COPIES}
        self.friends = {}

    def wait_players(self, what, copies, names, timeout_s, ready=False, since=None, contiguous=False):
        """Every copy in `copies` shows exactly these player names (ids 0..n-1, host first), all ready if asked."""
        want = sorted(names)

        def probe():
            for c in copies:
                pl = util.players_of(self.bots[c].status())
                if pl is None:
                    return f"{c} is not in a session", None
                got = sorted(n for _, n, _ in pl)
                if got != want:
                    return f"{c} shows {got}, want {want}", None
                ids = sorted(i for i, _, _ in pl)
                if (contiguous and ids != list(range(len(want)))) or len(set(ids)) != len(ids) or 0 not in ids:
                    return f"{c} ids {ids}", None
                if ready and not all(r for _, _, r in pl):
                    return f"{c} not all ready: {pl}", None
            return None, None

        until(what, timeout_s, probe, since)

    def friend(self, name):
        b = fakepeer.LevelBot(IP, PORT, self.build_hash, name, PASSWORD)
        b.start()
        return b

    def step3(self):
        self.step(3)
        self.join("P2", password=base.WRONG_PASSWORD)
        self.wait_refused("P2", util.text_wrong_password())
        self.wait_session("P1 still has only itself", ["P1"], 2)
        self.bots["P2"].call("leave")
        start = time.monotonic()
        self.join("P2")
        time.sleep(0.3)   # join order: Bob, Carol, Dave
        for n in FRIENDS:
            self.friends[n] = self.friend(n)
            time.sleep(0.3)
        self.wait_players("P1 and P2 report the same 4 players with ids 0-3", COPIES, ["Alice", "Bob"] + FRIENDS, 3, since=start, contiguous=True)

    def step4(self):
        self.step(4)
        # As in lobby_4p: someone leaves first, or the retry would be refused as "session full" instead.
        self.friends.pop("Carol").stop()
        self.wait_players("the others see Carol gone", COPIES, ["Alice", "Bob", "Dave"], 5)
        imp = self.friend(base.P2_NAME_OTHER_CAPITALS)
        try:
            until(f"{base.P2_NAME_OTHER_CAPITALS} is refused", 5,
                  lambda: (None if imp.refused is not None else "no answer yet", None))
            check(imp.refused == util.REASON_NAME_TAKEN, f"refusal reason is NameTaken (got {imp.refused})")
        finally:
            imp.stop(bye=False)
        self.wait_players("the others are unaffected", COPIES, ["Alice", "Bob", "Dave"], 2)
        self.friends["Carol"] = self.friend("Carol")
        self.wait_players("Carol is back: 4 players again", COPIES, ["Alice", "Bob"] + FRIENDS, 5)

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
            try:
                frame = garbage.recv_frame(8.0)
                raise Failure(f"the host answered random bytes with a frame: {frame!r}")
            except ConnectionError:
                say(f"  ok: the random-bytes peer was dropped after {time.monotonic() - start:.2f} s")
            except TimeoutError:
                raise Failure("the random-bytes peer was not dropped within 8 s") from None
        finally:
            garbage.close()
        self.wait_players("the 4 players are still connected", COPIES, ["Alice", "Bob"] + FRIENDS, 2)
        time.sleep(1.5)
        self.wait_players("and still connected 1.5 s later", COPIES, ["Alice", "Bob"] + FRIENDS, 2)

    def step6(self):
        self.step(6)
        start = time.monotonic()
        for c in COPIES:
            self.bots[c].call("ready", value=True)
        for n in FRIENDS:
            self.friends[n].set_ready(True)
        self.wait_players("P1 and P2 see all 4 ready", COPIES, ["Alice", "Bob"] + FRIENDS, 2, ready=True, since=start)
        self.screenshots("ready")

    def step7(self):
        self.step(7)
        start = time.monotonic()
        self.friends.pop("Dave").drop()
        self.wait_players("P1 and P2 see 3 players", COPIES, ["Alice", "Bob", "Carol"], 6, since=start)

    def step8(self):
        self.step(8)
        self.bots["P2"].call("leave")
        self.wait_players("P1 sees P2 gone", ["P1"], ["Alice", "Carol"], 5)
        expected = "P2 host failed: " + util.text_port_in_use(PORT)
        try:
            self.bots["P2"].call("host", port=PORT, password=PASSWORD)
        except RuntimeError as e:
            check(str(e) == expected, f"P2 cannot host and gets the port-in-use text (got {str(e)!r})")
        else:
            raise Failure(f"P2 hosted on {PORT} although P1 is hosting on it")
        check(self.bots["P2"].status().get("role") == "none", "P2 has no session afterwards")
        self.wait_players("P1's session is unaffected", ["P1"], ["Alice", "Carol"], 2)

    def run(self, min_free_gb, allow_others=False):
        say()
        say(f"--- step 1: {STEPS[1]}")
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code}); see its output above")
        try:
            self.setup()
            self.step2(); self.step3(); self.step4(); self.step5(); self.step6()
            self.step7(); self.step8(); self.step9(); self.step10_screenshots()
        finally:
            for f in self.friends.values():
                try:
                    f.stop()
                except Exception:  # noqa: BLE001
                    pass


def main(argv=None):
    ap = argparse.ArgumentParser(description="Lobby scenario: 2 real copies + 2 scripted friends.")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--allow-others", action="store_true", help="pass -AllowOthers to launch.ps1 (only with the owner's say)")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "lobby2-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if args.dry_run:
        for n, t in STEPS.items():
            say(f"  step {n}: {t}")
        return 0
    if os.path.exists(base.DIRTY_FLAG):
        say(f"REFUSED: {base.DIRTY_FLAG} exists; run launch.ps1 -Kill and owner-save.ps1 -Compare first.")
        return 2
    if base.something_listens(PORT):
        say(f"REFUSED: something already listens on {IP}:{PORT}")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    passed, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            logs_before = util.snapshot_logs(base.ROOT, COPIES)
            Scenario(out_dir).run(args.min_free_gb, args.allow_others)
            passed = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:  # noqa: BLE001
            say(f"FAIL: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SCENARIO OK" if passed and clean else "SCENARIO FAILED")
    return 0 if passed and clean else 1


if __name__ == "__main__":
    sys.exit(main())
