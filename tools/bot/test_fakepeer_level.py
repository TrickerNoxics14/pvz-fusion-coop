import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import fakepeer  # noqa: E402

# Same hex as tests/FusionMP.Core.Tests/LevelMessageTests.cs (GoldenMyPicks, GoldenLoaded, GoldenEnter).
GOLDEN_MY_PICKS = "05000000" "0200" "07000000" "00" "2c010000" "01" "01" "0000"
GOLDEN_LOADED = "05000000" "01" "0200" "6f6b" "0200" "01000000" "02000000"
GOLDEN_ENTER = ("03000000" "00000000" "0c000000" "feffffff" "01000000"
                "0100" "0100" "04000000" "ffffffff"
                "0100" "04000000"
                "0e"
                "0200" "00" "07" "01" "07"
                "0100" "01" "09000000"
                "02000000" "01000000" "0000")


class LevelMessageTests(unittest.TestCase):
    def test_my_picks_matches_csharp(self):
        self.assertEqual(fakepeer.encode_my_picks(5, [(7, False), (300, True)], True).hex(), GOLDEN_MY_PICKS)

    def test_level_loaded_matches_csharp(self):
        self.assertEqual(fakepeer.encode_level_loaded(5, True, "ok", [1, 2]).hex(), GOLDEN_LOADED)

    def test_level_enter_decodes_csharp_bytes(self):
        e = fakepeer.decode_level_enter(bytes.fromhex(GOLDEN_ENTER))
        self.assertEqual(e["seq"], 3)
        self.assertEqual((e["type"], e["number"], e["seed"], e["max_wave"]), (0, 12, -2, 1))
        self.assertEqual(e["waves"], [[(4, -1)]])
        self.assertEqual(e["zombie_types"], [4])
        self.assertEqual(e["total_slots"], 14)
        self.assertEqual(e["shares"], {0: 7, 1: 7})
        self.assertEqual(e["forced"], [(1, 9)])
        self.assertEqual((e["difficulty"], e["round"]), (2, 1))

    def test_level_enter_trailing_bytes_refused(self):
        with self.assertRaises(ValueError):
            fakepeer.decode_level_enter(bytes.fromhex(GOLDEN_ENTER + "00"))

    def test_welcome_and_level_end_decode(self):
        welcome = fakepeer.encode_string("s1") + bytes([2]) + bytes.fromhex("0100") + bytes([0]) + fakepeer.encode_string("Host") + bytes([1])
        self.assertEqual(fakepeer.decode_welcome(welcome), ("s1", 2))
        self.assertEqual(fakepeer.decode_level_end(bytes.fromhex("0700000004")), (7, 4))

    def test_set_ready_encodes_bool(self):
        self.assertEqual(fakepeer.encode_set_ready(True).hex(), "01")
        self.assertEqual(fakepeer.encode_set_ready(False).hex(), "00")

    def test_ping_encodes_i64(self):
        self.assertEqual(fakepeer.encode_ping(258).hex(), "0201000000000000")


class LevelBotTests(unittest.TestCase):
    def _host(self):
        import socket
        srv = socket.socket()
        srv.bind(("127.0.0.1", 0))
        srv.listen(1)
        srv.settimeout(5)   # a broken bot must fail the test, not hang it
        return srv, srv.getsockname()[1]

    def _run(self, **bot_args):
        import threading
        srv, port = self._host()
        got = []

        def host():
            conn, _ = srv.accept()
            peer = fakepeer.FakePeer.__new__(fakepeer.FakePeer)
            peer.sock, peer._buf = conn, b""
            t, _, _, _ = peer.recv_frame(5)
            got.append(t)  # Hello
            welcome = fakepeer.encode_string("s1") + bytes([1]) + bytes.fromhex("0000")
            peer.send_raw(fakepeer.encode_frame(fakepeer.MSG_WELCOME, 1, 0, welcome))
            peer.send_raw(fakepeer.encode_frame(fakepeer.MSG_LEVEL_ENTER, 2, 0, bytes.fromhex(GOLDEN_ENTER)))
            end = time_now() + 3
            while time_now() < end:
                try:
                    t, _, _, p = peer.recv_frame(0.5)
                except TimeoutError:
                    continue
                got.append((t, p))
            peer.close()

        from time import monotonic as time_now
        th = threading.Thread(target=host, daemon=True)
        th.start()
        bot = fakepeer.LevelBot("127.0.0.1", port, "H", "Fay", **bot_args)
        bot.start()
        th.join(10)
        bot.stop()
        srv.close()
        return got, bot

    def test_bot_loads_and_picks(self):
        got, bot = self._run(unlocked=[1, 2, 3], picks=[(2, False)], ready=True)
        types = [g[0] if isinstance(g, tuple) else g for g in got]
        self.assertEqual(types[0], fakepeer.MSG_HELLO)
        self.assertIn(fakepeer.MSG_PING, types)
        loaded = [p for t, p in got[1:] if t == fakepeer.MSG_LEVEL_LOADED]
        picks = [p for t, p in got[1:] if t == fakepeer.MSG_MY_PICKS]
        self.assertEqual(loaded, [fakepeer.encode_level_loaded(3, True, "", [1, 2, 3])])
        self.assertEqual(picks, [fakepeer.encode_my_picks(3, [(2, False)], True, 1)])
        self.assertEqual(bot.my_id, 1)
        self.assertEqual(bot.level_seq, 3)

    def test_bot_never_load_stays_silent(self):
        got, _ = self._run(never_load=True)
        types = [g[0] for g in got[1:]]
        self.assertNotIn(fakepeer.MSG_LEVEL_LOADED, types)
        self.assertNotIn(fakepeer.MSG_MY_PICKS, types)
        self.assertIn(fakepeer.MSG_PING, types)


if __name__ == "__main__":
    unittest.main()
