import os
import socket
import sys
import threading
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import fakepeer  # noqa: E402

GOLDEN = os.path.join(HERE, "..", "..", "tests", "FusionMP.Core.Tests", "golden", "hello_v1.bin")


class FakePeerTests(unittest.TestCase):
    def test_hello_matches_golden(self):
        with open(GOLDEN, "rb") as f:
            golden = f.read()
        hello = fakepeer.encode_hello(1, "abc", [("GameAssembly.dll", "00")], "Kai", "")
        self.assertEqual(fakepeer.encode_frame(1, 1, 0, hello), golden)

    def test_recv_frame_handles_partial_reads_and_timeout(self):
        srv = socket.socket()
        srv.bind(("127.0.0.1", 0))
        srv.listen(1)
        port = srv.getsockname()[1]
        frame = fakepeer.encode_frame(7, 3, 99, b"hello")

        def serve():
            c, _ = srv.accept()
            for i in range(len(frame)):
                c.sendall(frame[i:i + 1])
            self.done.wait(5)
            c.close()

        self.done = threading.Event()
        t = threading.Thread(target=serve, daemon=True)
        t.start()
        peer = fakepeer.FakePeer("127.0.0.1", port)
        try:
            self.assertEqual(peer.recv_frame(5), (7, 3, 99, b"hello"))
            with self.assertRaises(TimeoutError):
                peer.recv_frame(0.1)
        finally:
            self.done.set()
            peer.close()
            srv.close()


if __name__ == "__main__":
    unittest.main()
