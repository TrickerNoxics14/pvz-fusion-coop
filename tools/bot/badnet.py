"""A bad internet connection between two test copies on this PC.

A TCP relay: the friend joins the relay's port instead of the host's, and every chunk of bytes in either direction is held
back the way a slow, unsteady internet line would: a base delay, jitter, lag spikes (everything stops for a while, as when
a router or Wi-Fi hiccups and TCP resends), and a bandwidth cap. TCP keeps the order, so a chunk is never let out before the
one sent ahead of it. Profiles can be changed while the relay runs (set_profile), so a scenario can make the line worse mid-level.

Nothing here talks to anything but 127.0.0.1.
"""
from __future__ import annotations

import random
import socket
import threading
import time
from dataclasses import dataclass, field


@dataclass(frozen=True)
class Profile:
    name: str
    delay_ms: float = 0.0          # one way
    jitter_ms: float = 0.0         # +- around the delay (uniform)
    spike_every_s: float = 0.0     # 0 = no spikes; else on average one spike this often
    spike_ms: float = 0.0          # how long a spike holds everything
    kbps: float = 0.0              # 0 = no cap; kilobits per second, one way

    @property
    def rtt_ms(self) -> float:
        return 2 * self.delay_ms


# One-way numbers. "home" = a normal home line to a friend in the same region; "far" = another continent; "wifi" =
# a weak Wi-Fi with regular hiccups; "awful" = mobile data on a bad day.
PROFILES = {
    "none": Profile("none"),
    "home": Profile("home", delay_ms=25, jitter_ms=8),
    "far": Profile("far", delay_ms=110, jitter_ms=25),
    "wifi": Profile("wifi", delay_ms=40, jitter_ms=35, spike_every_s=8, spike_ms=350),
    "awful": Profile("awful", delay_ms=150, jitter_ms=60, spike_every_s=6, spike_ms=900, kbps=512),
}


@dataclass
class Line:
    """When each chunk of one direction may go out. Pure: the clock and the random numbers are given."""
    profile: Profile
    rng: random.Random = field(default_factory=lambda: random.Random(1))
    last_out: float = 0.0          # when the previous chunk goes out (order is kept)
    wire_free: float = 0.0         # when the bandwidth cap lets the next byte start
    spike_until: float = 0.0
    next_spike: float | None = None

    def release(self, now: float, size: int) -> float:
        p = self.profile
        if p.spike_every_s > 0:
            if self.next_spike is None:
                self.next_spike = now + self.rng.expovariate(1.0 / p.spike_every_s)
            while now >= self.next_spike:
                self.spike_until = max(self.spike_until, self.next_spike + p.spike_ms / 1000.0)
                self.next_spike += max(p.spike_ms / 1000.0, self.rng.expovariate(1.0 / p.spike_every_s))
        delay = max(0.0, p.delay_ms + (self.rng.uniform(-p.jitter_ms, p.jitter_ms) if p.jitter_ms else 0.0)) / 1000.0
        t = now + delay
        if p.kbps > 0:
            start = max(now, self.wire_free)
            self.wire_free = start + size * 8 / (p.kbps * 1000.0)
            t = max(t, self.wire_free + delay)
        if now < self.spike_until:
            t = max(t, self.spike_until + delay)
        t = max(t, self.last_out)
        self.last_out = t
        return t


class Relay:
    """listen_port on 127.0.0.1 -> target_port on 127.0.0.1, each direction through its own Line."""

    def __init__(self, listen_port: int, target_port: int, profile: Profile | str = "none", seed: int = 1):
        self.listen_port, self.target_port = listen_port, target_port
        self._profile = PROFILES[profile] if isinstance(profile, str) else profile
        self._seed = seed
        self._stop = threading.Event()
        self._lock = threading.Lock()
        self._lines: list[Line] = []
        self._socks: list[socket.socket] = []
        self.stats = {"connections": 0, "chunks": 0, "bytes": 0, "max_hold_ms": 0.0}
        self._srv: socket.socket | None = None
        self._thread: threading.Thread | None = None

    @property
    def profile(self) -> Profile:
        return self._profile

    def set_profile(self, profile: Profile | str):
        p = PROFILES[profile] if isinstance(profile, str) else profile
        with self._lock:
            self._profile = p
            for ln in self._lines:
                ln.profile = p
                ln.next_spike = None

    def start(self) -> "Relay":
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        s.bind(("127.0.0.1", self.listen_port))
        s.listen(16)
        s.settimeout(0.2)
        self._srv = s
        self._thread = threading.Thread(target=self._accept, name="badnet-accept", daemon=True)
        self._thread.start()
        return self

    def stop(self):
        self._stop.set()
        for x in [self._srv, *self._socks]:
            try:
                if x is not None:
                    x.close()
            except OSError:
                pass

    def cut(self):
        """Drops every open connection at once (a line that goes dead); new connections are still let through."""
        with self._lock:
            socks, self._socks = self._socks, []
        for x in socks:
            try:
                x.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
            try:
                x.close()
            except OSError:
                pass

    def __enter__(self):
        return self.start()

    def __exit__(self, *a):
        self.stop()

    def _accept(self):
        while not self._stop.is_set():
            try:
                c, _ = self._srv.accept()
            except (socket.timeout, OSError):
                continue
            try:
                u = socket.create_connection(("127.0.0.1", self.target_port), timeout=5)
            except OSError:
                c.close()
                continue
            for x in (c, u):
                x.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
                x.settimeout(None)
            with self._lock:
                self.stats["connections"] += 1
                self._socks += [c, u]
                n = self.stats["connections"]
                a = Line(self._profile, random.Random(self._seed * 1000 + n * 2))
                b = Line(self._profile, random.Random(self._seed * 1000 + n * 2 + 1))
                self._lines += [a, b]
            self._pipe(c, u, a)
            self._pipe(u, c, b)

    def _pipe(self, src: socket.socket, dst: socket.socket, line: Line):
        q: list[tuple[float, bytes]] = []
        cv = threading.Condition()
        done = {"eof": False}

        def reader():
            try:
                while not self._stop.is_set():
                    data = src.recv(65536)
                    if not data:
                        break
                    now = time.monotonic()
                    with self._lock:
                        t = line.release(now, len(data))
                        self.stats["chunks"] += 1
                        self.stats["bytes"] += len(data)
                        self.stats["max_hold_ms"] = max(self.stats["max_hold_ms"], (t - now) * 1000)
                    with cv:
                        q.append((t, data))
                        cv.notify()
            except OSError:
                pass
            with cv:
                done["eof"] = True
                cv.notify()

        def writer():
            try:
                while not self._stop.is_set():
                    with cv:
                        while not q and not done["eof"]:
                            cv.wait(0.2)
                        if not q:
                            break
                        t, data = q[0]
                    wait = t - time.monotonic()
                    if wait > 0:
                        time.sleep(wait)
                    with cv:
                        q.pop(0)
                    dst.sendall(data)
            except OSError:
                pass
            for x in (dst, src):
                try:
                    x.shutdown(socket.SHUT_RDWR)
                except OSError:
                    pass

        threading.Thread(target=reader, daemon=True).start()
        threading.Thread(target=writer, daemon=True).start()
