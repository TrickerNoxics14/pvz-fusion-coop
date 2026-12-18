import os
import random
import sys
import socket
import threading
import time
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from badnet import Line, Profile, PROFILES, Relay


class LineTests(unittest.TestCase):
    def test_no_profile_lets_chunks_out_at_once(self):
        ln = Line(PROFILES["none"])
        self.assertEqual(ln.release(10.0, 100), 10.0)

    def test_delay_and_jitter_stay_in_bounds(self):
        ln = Line(Profile("x", delay_ms=100, jitter_ms=20), random.Random(3))
        now = 0.0
        for i in range(500):
            now += 0.05
            t = ln.release(now, 50)
            self.assertGreaterEqual(t - now, 0.08 - 1e-9)

    def test_order_is_kept_even_when_jitter_would_swap_two_chunks(self):
        ln = Line(Profile("x", delay_ms=50, jitter_ms=50), random.Random(7))
        last, now = 0.0, 0.0
        for i in range(2000):
            now += 0.001
            t = ln.release(now, 10)
            self.assertGreaterEqual(t, last)
            last = t

    def test_bandwidth_cap_spaces_big_chunks(self):
        ln = Line(Profile("x", kbps=80))             # 10 kB/s
        t1 = ln.release(0.0, 10_000)                  # 1 s on the wire
        t2 = ln.release(0.0, 10_000)
        self.assertAlmostEqual(t1, 1.0, places=6)
        self.assertAlmostEqual(t2, 2.0, places=6)

    def test_a_spike_holds_everything_until_it_ends(self):
        ln = Line(Profile("x", delay_ms=10, spike_every_s=1, spike_ms=500), random.Random(1))
        ln.release(0.0, 1)
        ln.next_spike, ln.spike_until = 5.0, 0.0
        t = ln.release(5.1, 1)
        self.assertAlmostEqual(t, 5.5 + 0.010, places=6)
        self.assertAlmostEqual(ln.release(6.0, 1), 6.010, places=6)

    def test_spikes_happen_about_as_often_as_asked(self):
        ln = Line(Profile("x", spike_every_s=2, spike_ms=100), random.Random(5))
        held, now = 0, 0.0
        while now < 200:
            now += 0.01
            if ln.release(now, 1) > now + 1e-9:
                held += 1
        self.assertTrue(600 <= held <= 1300, held)   # ~100 spikes x 0.1 s each, sampled every 0.01 s = ~1000 held samples


class RelayTests(unittest.TestCase):
    def _echo_server(self):
        s = socket.socket()
        s.bind(("127.0.0.1", 0))
        s.listen(1)
        port = s.getsockname()[1]

        def run():
            c, _ = s.accept()
            while True:
                d = c.recv(65536)
                if not d:
                    break
                c.sendall(d)
            c.close()
        threading.Thread(target=run, daemon=True).start()
        return s, port

    def _free_port(self):
        s = socket.socket()
        s.bind(("127.0.0.1", 0))
        p = s.getsockname()[1]
        s.close()
        return p

    def test_bytes_arrive_whole_in_order_with_the_round_trip_delay(self):
        srv, port = self._echo_server()
        with Relay(self._free_port(), port, Profile("x", delay_ms=60)) as r:
            c = socket.create_connection(("127.0.0.1", r.listen_port))
            payload = bytes(range(256)) * 40
            t0 = time.monotonic()
            c.sendall(payload)
            got = b""
            while len(got) < len(payload):
                got += c.recv(65536)
            rtt = time.monotonic() - t0
            self.assertEqual(got, payload)
            self.assertGreaterEqual(rtt, 0.115)
            c.close()
        srv.close()

    def test_cut_drops_the_open_connection(self):
        srv, port = self._echo_server()
        with Relay(self._free_port(), port) as r:
            c = socket.create_connection(("127.0.0.1", r.listen_port))
            c.sendall(b"hi")
            self.assertEqual(c.recv(10), b"hi")
            r.cut()
            c.settimeout(2)
            self.assertEqual(c.recv(10), b"")
        srv.close()


if __name__ == "__main__":
    unittest.main()
