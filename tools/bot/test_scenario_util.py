"""Tests for the end-to-end scenario's helpers. No game, no registry: only temp files and a throwaway Python child."""
import contextlib
import importlib.util
import io
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, HERE)
import fakepeer  # noqa: E402
import scenario_util as util  # noqa: E402


def load_scenario():
    spec = importlib.util.spec_from_file_location("lobby_4p", os.path.join(HERE, "scenarios", "lobby_4p.py"))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def source(*parts):
    with open(os.path.join(REPO, "src", *parts), encoding="utf-8-sig") as f:
        return f.read()


class MatchesTheModSource(unittest.TestCase):
    def test_user_texts_are_the_ones_in_UserText_cs(self):
        cs = source("FusionMP.Core", "Session", "UserText.cs")
        for text in (util.text_wrong_password(), util.text_name_taken("{detail}"),
                     util.text_unreachable("{ip}", "{port}"), util.text_port_in_use("{port}")):
            literal = '"' + text.replace('"', '\\"') + '"'  # the whole C# string literal
            self.assertIn(literal, cs)

    def test_wire_numbers(self):
        cs = source("FusionMP.Core", "Net", "Messages.cs")
        self.assertIn(f"SessionFull = {util.REASON_SESSION_FULL}", cs)
        self.assertIn(f"Refuse = {util.MSG_REFUSE},", source("FusionMP.Core", "Net", "MsgType.cs"))

    def test_status_reports_the_build_hash(self):
        self.assertIn('["buildHash"]', source("FusionMP", "TestMode", "BotCommands.cs"))

    def test_lobby_status_reports_the_host_fields(self):
        cs = source("FusionMP", "Ui", "LobbyScreen.cs")
        self.assertIn('d["hostPort"]', cs)
        self.assertIn('d["hostPassword"]', cs)


NAMES = {"P1": "Alice", "P2": "Bob", "P3": "Carol"}


def statuses(ready=False):
    players = [{"id": i, "name": n, "ready": ready} for i, n in enumerate(NAMES.values())]
    return {c: {"role": "host" if i == 0 else "join", "state": "hosting" if i == 0 else "InLobby",
                "sessionId": "s1", "myId": i, "players": [dict(p) for p in players]}
            for i, c in enumerate(NAMES)}


class SessionCheck(unittest.TestCase):
    def test_consistent(self):
        self.assertIsNone(util.session_problem(statuses(), NAMES))
        self.assertIsNone(util.session_problem(statuses(ready=True), NAMES, ready=True))

    def bad(self, mutate, expect, **kw):
        st = statuses()
        mutate(st)
        problem = util.session_problem(st, NAMES, **kw)
        self.assertIsNotNone(problem)
        self.assertIn(expect, problem)

    def test_lost_join_with_a_stale_list_is_not_in_the_session(self):
        self.bad(lambda s: s["P2"].update(state="Lost"), "not in a session")

    def test_differing_lists(self):
        self.bad(lambda s: s["P3"]["players"].pop(), "P3 sees")

    def test_extra_player(self):
        def add(s):
            for st in s.values():
                st["players"].append({"id": 3, "name": "Dave", "ready": False})
        self.bad(add, "expected")

    def test_wrong_my_id(self):
        self.bad(lambda s: s["P2"].update(myId=2), "myId")

    def test_different_session(self):
        self.bad(lambda s: s["P2"].update(sessionId="s2"), "session ids")

    def test_id_out_of_range(self):
        def move(s):
            for st in s.values():
                st["players"][2]["id"] = 6
        self.bad(move, "0-5")

    def test_not_ready(self):
        def one_ready(s):
            for st in s.values():
                st["players"][0]["ready"] = True
        self.bad(one_ready, "not everyone is ready", ready=True)

    def test_missing_copy(self):
        self.bad(lambda s: s.pop("P3"), "no status")

    def test_lobby_status(self):
        self.assertEqual(util.lobby_status({"lobby": {"open": True, "status": "x"}}), "x")
        self.assertIsNone(util.lobby_status({"lobby": {"open": False}}))
        self.assertIsNone(util.lobby_status({}))

    def test_host_fields(self):
        self.assertEqual(util.host_fields({"lobby": {"hostPort": "7777", "hostPassword": ""}}), ("7777", ""))
        # A closed lobby or an older mod must not compare as "unchanged".
        for status in ({}, {"lobby": {"open": False}}, {"lobby": {"hostPort": "7777"}}):
            with self.assertRaises(ValueError):
                util.host_fields(status)


class Wire(unittest.TestCase):
    def test_parse_refuse(self):
        self.assertEqual(util.parse_refuse(b"\x04" + fakepeer.encode_string("")), (4, ""))
        self.assertEqual(util.parse_refuse(b"\x02" + fakepeer.encode_string("bOB")), (2, "bOB"))

    def test_parse_refuse_rejects_bad_lengths(self):
        for payload in (b"", b"\x04\x00", b"\x04\x02\x00a", b"\x04\x00\x00x"):
            with self.assertRaises(ValueError):
                util.parse_refuse(payload)


class RunLogs(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = self.tmp.name

    def write(self, copy, name, text):
        folder = os.path.join(self.root, copy, "UserData", "FusionMP", "logs")
        os.makedirs(folder, exist_ok=True)
        path = os.path.join(folder, name)
        with open(path, "a", encoding="utf-8") as f:
            f.write(text)
        return path

    def test_only_new_or_grown_jsonl_files(self):
        self.write("P1", "old.jsonl", "a\n")
        self.write("P1", "grows.jsonl", "a\n")
        before = util.snapshot_logs(self.root, ["P1", "P2"])  # P2 has no log folder yet
        grown = self.write("P1", "grows.jsonl", "b\n")
        new = self.write("P2", "new.jsonl", "c\n")
        self.write("P2", "new.log", "c\n")
        self.write("P2", "empty.jsonl", "")
        files = util.new_logs(before, util.snapshot_logs(self.root, ["P1", "P2"]))
        self.assertEqual(files, sorted([grown, new]))
        self.assertEqual(util.copies_without_logs(self.root, ["P1", "P2", "P3"], files), ["P3"])


class OwnerSave(unittest.TestCase):
    def test_needs_both_the_line_and_exit_0(self):
        self.assertTrue(util.owner_save_unchanged(0, "x\r\nOWNER SAVE UNCHANGED\r\n"))
        self.assertFalse(util.owner_save_unchanged(1, "OWNER SAVE UNCHANGED\n"))
        self.assertFalse(util.owner_save_unchanged(0, "OWNER SAVE CHANGED\n"))
        self.assertFalse(util.owner_save_unchanged(0, ""))


class PickingTheProcess(unittest.TestCase):
    PIDS = '[{"copy":"P1","pid":11,"start":134000000000000001},{"copy":"P4","pid":44,"start":134000000000000004}]'

    def test_pick(self):
        self.assertEqual(util.pick_pid(self.PIDS, "P4"), (44, 134000000000000004))
        self.assertEqual(util.pick_pid('{"copy":"P4","pid":4,"start":5}', "P4"), (4, 5))

    def test_pick_refuses_none_or_two(self):
        for text in ("[]", '[{"copy":"P4","pid":1,"start":2},{"copy":"P4","pid":3,"start":4}]'):
            with self.assertRaises(ValueError):
                util.pick_pid(text, "P4")

    def test_only_a_program_under_the_folder_with_the_recorded_start(self):
        folder = r"C:\Games\PvZF_MP\P4"
        exe = folder + r"\PlantsVsZombiesRH.exe"
        self.assertIsNone(util.kill_target_problem(exe, 7, 7, folder))
        self.assertIsNone(util.kill_target_problem(exe.upper(), 7, 7, folder))
        self.assertIn("reused", util.kill_target_problem(exe, 8, 7, folder))
        for other in (r"D:\Own\PlantsVsZombiesRH.exe", r"C:\Games\PvZF_MP\P44\PlantsVsZombiesRH.exe",
                      folder + r"\..\P1\PlantsVsZombiesRH.exe"):
            self.assertIn("not under", util.kill_target_problem(other, 7, 7, folder))


@unittest.skipUnless(sys.platform == "win32" and shutil.which("pwsh"), "needs Windows and pwsh")
class KillAndToolsOnThisMachine(unittest.TestCase):
    """The Windows plumbing, tried on a throwaway Python child and a throwaway .ps1."""

    def child(self):
        proc = subprocess.Popen([sys.executable, "-I", "-c", "import time; time.sleep(60)"])

        def stop():
            if proc.poll() is None:
                proc.kill()
            proc.wait(30)

        self.addCleanup(stop)
        # launch.ps1 records StartTime.ToFileTimeUtc() in pids.json; the kill must accept exactly that value.
        out = subprocess.run(["pwsh", "-NoProfile", "-Command",
                              f"$p = Get-Process -Id {proc.pid}; $p.StartTime.ToFileTimeUtc(); $p.Path"],
                             capture_output=True, text=True, check=True, timeout=60).stdout.split("\n")
        return proc, int(out[0]), os.path.dirname(out[1].strip())

    def test_kills_the_recorded_process_and_refuses_anything_else(self):
        proc, started, folder = self.child()
        with self.assertRaisesRegex(RuntimeError, "not under"):
            util.kill_verified(proc.pid, started, os.path.join(folder, "elsewhere"))
        with self.assertRaisesRegex(RuntimeError, "reused"):
            util.kill_verified(proc.pid, started + 1, folder)
        time.sleep(0.2)
        self.assertIsNone(proc.poll(), "a refused kill must leave the process running")
        util.kill_verified(proc.pid, started, folder)
        self.assertIsNotNone(proc.wait(30))
        with self.assertRaises(RuntimeError):
            util.kill_verified(proc.pid, started, folder)

    def test_run_tool_captures_script_output_and_exit_code(self):
        scenario = load_scenario()
        with tempfile.TemporaryDirectory() as tmp:
            script = os.path.join(tmp, "say.ps1")
            with open(script, "w", encoding="utf-8") as f:
                f.write("Write-Host 'OWNER SAVE UNCHANGED'\nexit 3\n")
            with contextlib.redirect_stdout(io.StringIO()) as shown:
                code, output = scenario.run_tool(scenario.pwsh(script), 60, "say", tmp)
        self.assertEqual(code, 3)
        self.assertTrue(util.owner_save_unchanged(0, output), repr(output))
        self.assertIn("[say] OWNER SAVE UNCHANGED", shown.getvalue())

    def test_run_tool_stops_a_tool_that_overruns(self):
        # A launch left running would keep starting copies while the cleanup kills them.
        scenario = load_scenario()
        started = []
        real_popen = subprocess.Popen

        def spy(*args, **kw):
            started.append(real_popen(*args, **kw))
            return started[-1]

        with tempfile.TemporaryDirectory() as tmp:
            script = os.path.join(tmp, "slow.ps1")
            with open(script, "w", encoding="utf-8") as f:
                f.write("Start-Sleep -Seconds 60")
            with mock.patch.object(subprocess, "Popen", side_effect=spy), contextlib.redirect_stdout(io.StringIO()):
                with self.assertRaisesRegex(scenario.Failure, "did not finish"):
                    scenario.run_tool(scenario.pwsh(script), 1, "slow", tmp)
            self.assertIsNotNone(started[0].poll())


class ScenarioWithoutAGame(unittest.TestCase):
    def setUp(self):
        self.scenario = load_scenario()
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)

    def test_imports_as_the_controller_runs_it(self):
        # python -I leaves the script's folder off sys.path. Loads the file without calling main().
        done = subprocess.run(
            [sys.executable, "-I", "-c", "import runpy, sys; runpy.run_path(sys.argv[1], run_name='imported')",
             os.path.join(HERE, "scenarios", "lobby_4p.py")], capture_output=True, text=True, timeout=60)
        self.assertEqual(done.returncode, 0, done.stderr)

    def test_dry_run_starts_no_process_and_creates_nothing(self):
        out_dir = os.path.join(self.tmp.name, "out")
        forbidden = AssertionError("dry run must not start or connect anything")
        with mock.patch.object(subprocess, "Popen", side_effect=forbidden), \
                mock.patch.object(self.scenario.socket, "socket", side_effect=forbidden), \
                contextlib.redirect_stdout(io.StringIO()) as shown:
            code = self.scenario.main(["--dry-run", "--min-free-gb", "9", "--out-dir", out_dir])
        text = shown.getvalue()
        self.assertEqual(code, 0, text)
        self.assertFalse(os.path.exists(out_dir))
        self.assertIn("-Copies P1,P2,P3,P4 -MinFreeGB 9.0", text)
        self.assertNotIn("AllowOthers", text)
        for n in range(1, 11):
            self.assertIn(f"step {n}: ", text)

    def run_main_with_fake_tools(self, launch_exit, compare_line="OWNER SAVE UNCHANGED", interrupt=False):
        """main() with every child tool and the game replaced; returns (exit code, tool labels in order, output)."""
        calls = []

        def fake_tool(args, timeout_s, label, out_dir):
            calls.append(label)
            self.assertNotIn("-AllowOthers", args)
            if label == "launch":
                if interrupt:
                    raise KeyboardInterrupt
                return launch_exit, ""
            return 0, compare_line if label == "owner-compare" else ""

        s = self.scenario
        with mock.patch.object(s, "run_tool", side_effect=fake_tool), \
                mock.patch.object(s, "something_listens", return_value=False), \
                mock.patch.object(s, "DIRTY_FLAG", os.path.join(self.tmp.name, "no.flag")), \
                mock.patch.object(s, "ROOT", self.tmp.name), \
                contextlib.redirect_stdout(io.StringIO()) as shown:
            code = s.main(["--out-dir", os.path.join(self.tmp.name, "out")])
        return code, calls, shown.getvalue()

    def test_refused_launch_still_kills_and_compares(self):
        code, calls, text = self.run_main_with_fake_tools(launch_exit=2)
        self.assertEqual(code, 1)
        self.assertEqual(calls, ["owner-snapshot", "launch", "kill", "owner-compare"])
        self.assertIn("SCENARIO FAILED", text)
        self.assertNotIn("SCENARIO OK", text)

    def test_interrupt_still_kills_and_compares(self):
        code, calls, text = self.run_main_with_fake_tools(launch_exit=0, interrupt=True)
        self.assertEqual(code, 1)
        self.assertEqual(calls, ["owner-snapshot", "launch", "kill", "owner-compare"])
        self.assertIn("INTERRUPTED", text)

    def test_changed_owner_save_is_reported(self):
        _, _, text = self.run_main_with_fake_tools(launch_exit=2, compare_line="OWNER SAVE CHANGED")
        self.assertIn("OWNER SAVE NOT CONFIRMED UNCHANGED", text)

    def write_log(self, copy, name, entries):
        folder = os.path.join(self.tmp.name, copy, "UserData", "FusionMP", "logs")
        os.makedirs(folder, exist_ok=True)
        with open(os.path.join(folder, name), "w", encoding="utf-8") as f:
            for lvl, msg in entries:
                f.write(json.dumps({"t": "2026-01-01T10:00:00.000", "ht": 1, "p": copy, "cat": "ERROR",
                                    "lvl": lvl, "msg": msg}) + "\n")

    def merged_problems(self, errors_in_p3):
        for c in self.scenario.COPIES:
            extra = [("Error", "Net.Tick failed: boom")] if errors_in_p3 and c == "P3" else []
            self.write_log(c, "s1_x_1.jsonl", [("Info", "fine"), ("Warn", "a dropped player is not an error")] + extra)
        with mock.patch.object(self.scenario, "ROOT", self.tmp.name), \
                mock.patch.object(self.scenario, "run_tool", return_value=(0, "")), \
                contextlib.redirect_stdout(io.StringIO()):
            return self.scenario.merge_logs({}, self.tmp.name)

    def test_an_error_in_any_copys_log_fails_the_run(self):
        problems = self.merged_problems(errors_in_p3=True)
        self.assertEqual(len(problems), 1, problems)
        self.assertIn("1 Error-level log entries", problems[0])

    def test_warnings_alone_do_not_fail_the_run(self):
        self.assertEqual(self.merged_problems(errors_in_p3=False), [])

    def test_a_failed_patch_fails_the_run(self):
        class Fake:
            def __init__(self, failed):
                self.failed = failed

            def call(self, cmd, **kw):
                return self.status()

            def status(self):
                return {"isolation": {"applied": True, "alarms": 0}, "buildHash": "h", "failedPatches": self.failed}

        s = self.scenario
        run = s.Scenario(self.tmp.name)
        run.bots = {c: Fake(["SaveInfo.GetDataPath (isolation)"] if c == "P2" else []) for c in s.COPIES}
        for c, bot in run.bots.items():
            bot.id = c
        with contextlib.redirect_stdout(io.StringIO()):
            with self.assertRaisesRegex(s.Failure, "P2 has no failed patches"):
                run.setup()

    def run_step9(self, join_overwrites=()):
        """step9 against a fake P2. join_overwrites: the host settings a join wrongly writes over."""
        s = self.scenario
        unreachable = util.text_unreachable(s.IP, s.DEAD_PORT)

        class Fake:
            saved = {"hostPort": "7777", "hostPassword": s.PASSWORD}
            shown = {}
            joined = False

            def call(self, cmd, **kw):
                if cmd == "join":
                    self.joined = True
                    written = {"hostPort": str(kw["port"]), "hostPassword": kw["password"]}
                    self.saved = {**self.saved, **{key: written[key] for key in join_overwrites}}
                elif cmd == "lobby-open":
                    self.shown = dict(self.saved)  # the screen reads the saved settings only when it opens
                return self.status()

            def status(self):
                return {"fps": 60, "lobby": {**self.shown, "status": unreachable if self.joined else ""}}

        run = s.Scenario(self.tmp.name)
        run.bots = {"P2": Fake()}
        with mock.patch.object(s, "something_listens", return_value=False), \
                mock.patch.object(s.time, "sleep"), \
                contextlib.redirect_stdout(io.StringIO()):
            run.step9()

    def test_step9_passes_when_the_join_leaves_the_host_settings_alone(self):
        self.run_step9()

    def test_step9_fails_when_a_join_overwrites_a_host_setting(self):
        for key in ("hostPort", "hostPassword"):
            with self.subTest(key), self.assertRaisesRegex(self.scenario.Failure, "host port and password"):
                self.run_step9(join_overwrites=(key,))

    def test_leftover_session_refuses_before_touching_anything(self):
        flag = os.path.join(self.tmp.name, "registry-dirty.flag")
        open(flag, "w").close()
        with mock.patch.object(self.scenario, "DIRTY_FLAG", flag), \
                mock.patch.object(subprocess, "Popen", side_effect=AssertionError("no process")), \
                contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(self.scenario.main(["--out-dir", os.path.join(self.tmp.name, "out")]), 2)

class WaitForTests(unittest.TestCase):
    def test_tolerates_errors_until_ready(self):
        calls = {"n": 0}

        def ask():
            calls["n"] += 1
            if calls["n"] < 3:
                raise RuntimeError("timed out waiting for the main thread")
            return {"phase": "Picking"}

        r = util.wait_for(ask, lambda s: s["phase"] == "Picking", timeout=5, sleep=0)
        self.assertEqual(r["phase"], "Picking")
        self.assertEqual(calls["n"], 3)

    def test_times_out_with_last_value_and_error(self):
        t = {"now": 0.0}

        def clock():
            t["now"] += 1.0
            return t["now"]

        with self.assertRaises(TimeoutError) as cm:
            util.wait_for(lambda: {"phase": "Loading"}, lambda s: False, timeout=5, sleep=0, clock=clock, what="joiner picking")
        self.assertIn("joiner picking", str(cm.exception))
        self.assertIn("Loading", str(cm.exception))


if __name__ == "__main__":
    unittest.main()
