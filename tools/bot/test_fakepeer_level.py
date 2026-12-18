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
                "02000000" "01000000" "0000" "0000" "00")   # ... difficulty, round, pool, host plants, PanHold (added later, protocol 21)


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
        self.assertFalse(e["pan_hold"])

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


class BeltMessageTests(unittest.TestCase):
    def test_the_bot_skips_belt_poses_and_other_unknown_messages(self):
        bot = fakepeer.LevelBot("127.0.0.1", 1, "abc", "Kai")
        for t, junk in ((fakepeer.MSG_BELT_POSE, bytes.fromhex("ffffffffffffff")), (fakepeer.MSG_BELT_STATE, b""), (39, bytes(1)), (200, b"junk"),
                        (fakepeer.MSG_FLUSH_MARK, bytes.fromhex("ffffffffffffffff")), (fakepeer.MSG_ANIM_BATCH, bytes.fromhex("ff" * 40)), (fakepeer.MSG_ANIM_FULL, b"")):
            bot._handle(t, junk)   # nothing raised, nothing recorded
        self.assertIsNone(bot.started)
        self.assertEqual(bot.replies, {})

    def test_cursor_carries_the_held_card_number(self):
        self.assertEqual(fakepeer.encode_cursor(3, 1.0, 2.0, 1, 7, 2, 9).hex(),
                         "03000000" "0100" "00" "0000803f" "00000040" "01" "07000000" "02" "09000000")
        self.assertEqual(fakepeer.PROTOCOL, 27)

    def test_end_cue_is_decoded_and_kept(self):
        # EndCue (43, protocol 20): seq, host tick, kind (1 lose, 2 award), text, numbers
        import struct
        payload = struct.pack("<IIB", 7, 5000, 1) + struct.pack("<H", 5) + b"hello" + struct.pack("<H", 2) + struct.pack("<qq", 3, 4)
        self.assertEqual(fakepeer.MSG_END_CUE, 43)
        self.assertEqual(fakepeer.decode_end_cue(payload), {"seq": 7, "tick": 5000, "kind": 1, "text": "hello", "numbers": [3, 4]})
        bot = fakepeer.LevelBot("127.0.0.1", 1, "abc", "Kai")
        bot._handle(fakepeer.MSG_END_CUE, payload)
        self.assertEqual([c["kind"] for c in bot.end_cues], [1])
        with self.assertRaises(ValueError):
            fakepeer.decode_end_cue(payload + b"x")

    def test_pan_messages_match_the_mod(self):
        # PanReady (44): seq. PanAt (45): seq, host tick (protocol 21). The opening camera pan is held until the host's moment.
        self.assertEqual((fakepeer.MSG_PAN_READY, fakepeer.MSG_PAN_AT, fakepeer.MSG_PAN_MOVE), (44, 45, 46))
        self.assertEqual(fakepeer.PROTOCOL, 27)
        self.assertEqual(fakepeer.decode_pan_move(bytes.fromhex("07000000" "5e010000")), (7, 350))
        with self.assertRaises(Exception):   # truncated
            fakepeer.decode_pan_move(bytes.fromhex("07000000"))
        with self.assertRaises(ValueError):   # trailing byte
            fakepeer.decode_pan_move(bytes.fromhex("07000000" "5e010000" "00"))
        self.assertEqual(fakepeer.encode_pan_ready(7).hex(), "07000000")
        self.assertEqual(fakepeer.decode_pan_at(bytes.fromhex("07000000" "88130000")), (7, 5000))
        with self.assertRaises(ValueError):
            fakepeer.decode_pan_at(bytes.fromhex("07000000" "88130000" "00"))

    def test_the_bot_says_ready_when_the_host_holds_the_pan(self):
        class Sent:
            def __init__(self): self.out = []
            def send_raw(self, b): self.out.append(b)
        bot = fakepeer.LevelBot("127.0.0.1", 1, "abc", "Kai")
        bot.peer = Sent()
        held = bytes.fromhex(GOLDEN_ENTER[:-2] + "01")
        bot._handle(fakepeer.MSG_LEVEL_ENTER, held)
        types = [int.from_bytes(b[4:6], "little") for b in bot.peer.out]
        self.assertIn(fakepeer.MSG_PAN_READY, types)
        bot.peer.out.clear()
        bot._handle(fakepeer.MSG_LEVEL_ENTER, bytes.fromhex(GOLDEN_ENTER))
        types = [int.from_bytes(b[4:6], "little") for b in bot.peer.out]
        self.assertNotIn(fakepeer.MSG_PAN_READY, types)
        bot._handle(fakepeer.MSG_PAN_AT, bytes.fromhex("03000000" "88130000"))
        self.assertEqual(bot.pan_at, (3, 5000))
        bot._handle(fakepeer.MSG_PAN_MOVE, bytes.fromhex("03000000" "5e010000"))
        self.assertEqual(bot.pan_move, (3, 350))

    def test_animation_message_numbers_match_the_mod(self):
        self.assertEqual((fakepeer.MSG_FLUSH_MARK, fakepeer.MSG_ANIM_BATCH, fakepeer.MSG_ANIM_FULL), (40, 41, 42))


if __name__ == "__main__":
    unittest.main()
