import contextlib
import io
import subprocess
import time
import json
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import logmerge_core as logmerge  # noqa: E402


def entry(t, ht, p, cat="NET", lvl="Info", msg="m"):
    return {"t": t, "ht": ht, "f": 0, "tick": 0, "sid": "s1", "p": p, "cat": cat, "lvl": lvl, "msg": msg}


class MergeTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)

    def write(self, name, entries):
        path = os.path.join(self.tmp.name, name)
        with open(path, "w", encoding="utf-8") as f:
            for e in entries:
                f.write((e if isinstance(e, str) else json.dumps(e)) + "\n")
        return path

    def run_merge(self, files, extra=()):
        out = os.path.join(self.tmp.name, "merged.txt")
        so, se = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(so), contextlib.redirect_stderr(se):
            code = logmerge.main([*files, "-o", out, *extra])
        with open(out, encoding="utf-8") as f:
            lines = f.read().splitlines()
        return code, lines, so.getvalue(), se.getvalue()

    def test_merge_orders_by_ht(self):
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.000", 100, "Host", msg="a1"),
                                           entry("2026-01-01T10:00:00.300", 300, "Host", msg="a3")])
        b = self.write("s1_Kai_d.jsonl", [entry("2026-01-01T10:00:00.200", 200, "Kai", msg="b2"),
                                          entry("2026-01-01T10:00:00.400", 400, "Kai", msg="b4")])
        code, lines, _, _ = self.run_merge([a, b])
        self.assertEqual(code, 0)
        self.assertEqual([l.split(" | ")[-1] for l in lines], ["a1", "b2", "a3", "b4"])
        self.assertEqual(lines[0], "100.0 | Host | NET | Info | a1")

    def test_first_desync_marked(self):
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.000", 100, "Host"),
                                           entry("2026-01-01T10:00:00.300", 300, "Host", "SYNC", "Warn", "bad1")])
        b = self.write("s1_Kai_d.jsonl", [entry("2026-01-01T10:00:00.200", 200, "Kai", "SYNC", "Info", "fine"),
                                          entry("2026-01-01T10:00:00.400", 400, "Kai", "SYNC", "Error", "bad2")])
        code, lines, _, _ = self.run_merge([a, b])
        self.assertEqual(code, 2)
        i = lines.index(">>> FIRST DESYNC <<<")
        self.assertTrue(lines[i + 1].endswith("bad1"))
        self.assertEqual(lines.count(">>> FIRST DESYNC <<<"), 1)

    def test_around_prints_neighbours_from_all_players(self):
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.000", 100, "Host", msg="x1"),
                                           entry("2026-01-01T10:00:00.300", 300, "Host", "SYNC", "Warn", "bad"),
                                           entry("2026-01-01T10:00:00.500", 500, "Host", msg="x5")])
        b = self.write("s1_Kai_d.jsonl", [entry("2026-01-01T10:00:00.200", 200, "Kai", msg="y2"),
                                          entry("2026-01-01T10:00:00.400", 400, "Kai", msg="y4")])
        code, _, out, _ = self.run_merge([a, b], ["--around", "1"])
        self.assertEqual(code, 2)
        self.assertIn("y2", out)
        self.assertIn("bad", out)
        self.assertIn("y4", out)
        self.assertNotIn("x1", out)
        self.assertNotIn("x5", out)
        self.assertIn("Kai", out)

    def test_no_desync_exit0(self):
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.000", 100, "Host", "SYNC", "Info")])
        code, lines, _, _ = self.run_merge([a])
        self.assertEqual(code, 0)
        self.assertNotIn(">>> FIRST DESYNC <<<", lines)

    def test_negative_ht_placed_by_local_time(self):
        # Kai's first entry has no host time; 50 ms before his entry with ht=250 => ~200.
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.100", 100, "Host", msg="a100"),
                                           entry("2026-01-01T10:00:00.300", 300, "Host", msg="a300")])
        b = self.write("s1_Kai_d.jsonl", [entry("2026-01-01T10:00:00.200", -1, "Kai", msg="b_unknown"),
                                          entry("2026-01-01T10:00:00.250", 250, "Kai", msg="b250")])
        code, lines, _, _ = self.run_merge([a, b])
        self.assertEqual([l.split(" | ")[-1] for l in lines], ["a100", "b_unknown", "b250", "a300"])

    def test_file_without_any_ht_uses_local_time(self):
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.100", 100, "Host", msg="a100"),
                                           entry("2026-01-01T10:00:00.300", 300, "Host", msg="a300")])
        b = self.write("s1_Kai_d.jsonl", [entry("2026-01-01T10:00:00.200", -1, "Kai", msg="b200")])
        _, lines, _, _ = self.run_merge([a, b])
        self.assertEqual([l.split(" | ")[-1] for l in lines], ["a100", "b200", "a300"])

    def test_bad_lines_skipped_and_player_from_filename(self):
        e = entry("2026-01-01T10:00:00.100", 100, "x")
        del e["p"]
        a = self.write("s1_Mia_20260101.jsonl", ["not json", e, "[1]"])
        code, lines, _, err = self.run_merge([a])
        self.assertEqual(code, 0)
        self.assertEqual(lines, ["100.0 | Mia | NET | Info | m"])
        self.assertIn("skipped 2 bad lines in", err)

    def test_ties_break_by_file_then_line(self):
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.100", 100, "Host", msg="a1"),
                                           entry("2026-01-01T10:00:00.100", 100, "Host", msg="a2")])
        b = self.write("s1_Kai_d.jsonl", [entry("2026-01-01T10:00:00.100", 100, "Kai", msg="b1")])
        _, lines, _, _ = self.run_merge([a, b])
        self.assertEqual([l.split(" | ")[-1] for l in lines], ["a1", "a2", "b1"])

    def test_fractional_ht_orders_correctly(self):
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.100", 100.9, "Host", msg="a")])
        b = self.write("s1_Kai_d.jsonl", [entry("2026-01-01T10:00:00.100", 100.2, "Kai", msg="b")])
        _, lines, _, _ = self.run_merge([a, b])
        self.assertEqual(lines, ["100.2 | Kai | NET | Info | b", "100.9 | Host | NET | Info | a"])

    def test_cli_stdout_is_utf8(self):
        msg = "مرحبا 中文 😀"
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.100", 100, msg, "SYNC", "Warn", msg)])
        env = {k: v for k, v in os.environ.items() if k != "PYTHONIOENCODING"}
        r = subprocess.run([sys.executable, "-I", os.path.join(HERE, "logmerge.py"), a, "--around", "1"],
                           capture_output=True, env=env)
        self.assertEqual(r.returncode, 2, r.stderr)
        out = r.stdout.decode("utf-8")
        self.assertIn(msg, out)

    def test_many_unknown_ht_is_linear_and_monotonic(self):
        n = 50000
        lines = [json.dumps(entry("2026-01-01T10:00:%02d.%03d" % (i // 1000 % 60, i % 1000), -1, "Kai", msg=str(i)))
                 for i in range(n)]
        lines.append(json.dumps(entry("2026-01-01T10:01:00.000", 5000, "Kai", msg="known")))
        a = self.write("s1_Kai_d.jsonl", lines)
        t0 = time.time()
        _, out, _, _ = self.run_merge([a])
        self.assertLess(time.time() - t0, 2.0)
        self.assertEqual(len(out), n + 1)

    def test_two_players_both_called_Player_are_told_apart_by_their_tag(self):
        def tagged(t, ht, p, tag, msg, **kw):
            return dict(entry(t, ht, p, msg=msg, **kw), i=tag)

        a = self.write("nosession_Player_1.jsonl", [tagged("2026-01-01T10:00:00.100", 100, "Player", "aaaaaa", "a1"),
                                                    tagged("2026-01-01T10:00:00.300", 300, "Alice", "aaaaaa", "a2")])
        b = self.write("nosession_Player_2.jsonl", [tagged("2026-01-01T10:00:00.200", 200, "Player", "bbbbbb", "b1"),
                                                    tagged("2026-01-01T10:00:00.400", 400, "Bob", "bbbbbb", "b2",
                                                           cat="SYNC", lvl="Warn")])
        code, lines, out, _ = self.run_merge([a, b], ["--around", "3"])
        self.assertEqual(code, 2)
        who = [l.split(" | ")[1] for l in lines if " | " in l]
        self.assertEqual(who, ["Player#aaaaaa", "Player#bbbbbb", "Alice#aaaaaa", "Bob#bbbbbb"])
        self.assertIn("] 100.0 | Player#aaaaaa | ", out)  # --around uses the same labels
        self.assertIn("] 200.0 | Player#bbbbbb | ", out)

    def untagged(self, folder, name, msg, ht):
        os.makedirs(os.path.join(self.tmp.name, folder), exist_ok=True)
        return self.write(os.path.join(folder, name), [entry("2026-01-01T10:00:00.100", ht, "Player", msg=msg)])

    def test_old_logs_with_one_name_from_two_copies_are_labelled_by_copy(self):
        a = self.untagged(os.path.join("P3", "logs"), "s1_Player_1.jsonl", "three", 100)
        b = self.untagged(os.path.join("P4", "logs"), "s1_Player_1.jsonl", "four", 200)
        _, lines, _, _ = self.run_merge([a, b])
        self.assertEqual([l.split(" | ")[1] for l in lines], ["Player#P3", "Player#P4"])

    def test_old_logs_with_one_name_from_two_unnamed_folders_are_numbered(self):
        a = self.untagged(os.path.join("mine", "logs"), "s1_Player_1.jsonl", "a", 100)
        b = self.untagged(os.path.join("friend", "logs"), "s1_Player_1.jsonl", "b", 200)
        _, lines, _, _ = self.run_merge([a, b])
        self.assertEqual([l.split(" | ")[1] for l in lines], ["Player#1", "Player#2"])

    def test_old_logs_of_one_game_keep_the_plain_name(self):
        a = self.untagged(os.path.join("P1", "logs"), "nosession_Player_1.jsonl", "a", 100)
        b = self.untagged(os.path.join("P1", "logs"), "s1_Player_2.jsonl", "b", 200)
        _, lines, _, _ = self.run_merge([a, b])
        self.assertEqual([l.split(" | ")[1] for l in lines], ["Player", "Player"])

    def test_newlines_in_a_message_stay_on_one_line(self):
        a = self.write("s1_Host_d.jsonl", [entry("2026-01-01T10:00:00.100", 100, "Host", "SYNC", "Warn",
                                                 "boom\r\n   at Board.Update()\nat X")])
        code, lines, out, _ = self.run_merge([a], ["--around", "1"])
        self.assertEqual(code, 2)
        self.assertEqual(lines, [">>> FIRST DESYNC <<<", "100.0 | Host | SYNC | Warn | boom\\n   at Board.Update()\\nat X"])
        self.assertEqual(len([l for l in out.splitlines() if "Board.Update" in l]), 1)

    def test_estimate_never_goes_below_previous_entry(self):
        a = self.write("s1_Kai_d.jsonl", [entry("2026-01-01T10:00:00.000", 100, "Kai", msg="k"),
                                          entry("2026-01-01T10:00:00.500", -1, "Kai", msg="u"),
                                          entry("2026-01-01T10:00:00.600", 110, "Kai", msg="z")])
        _, lines, _, _ = self.run_merge([a])
        self.assertEqual([l.split(" | ")[-1] for l in lines], ["k", "u", "z"])


if __name__ == "__main__":
    unittest.main()
