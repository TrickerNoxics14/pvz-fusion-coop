"""Independent Python implementation of the FusionMP wire format (for tests and bots).

Frame:  u32 length (= 10 + len(payload)) | u16 type | u32 seq | u32 hostTick | payload
All integers little-endian. Strings: u16 BYTE length + UTF-8. Arrays: u16 count.
Hello (type 1): u16 protocol, string buildHash, BuildFile[] (string name, string sha256),
                string name, string password.
"""
import socket
import struct
import time

MSG_HELLO = 1
HEADER_REST = 10  # type(2) + seq(4) + tick(4)


def encode_string(s: str) -> bytes:
    raw = s.encode("utf-8")
    if len(raw) > 0xFFFF:
        raise ValueError("string too long")
    return struct.pack("<H", len(raw)) + raw


def encode_frame(msg_type: int, seq: int, tick: int, payload: bytes = b"") -> bytes:
    return struct.pack("<IHII", HEADER_REST + len(payload), msg_type, seq, tick) + payload


PROTOCOL = 27  # must equal FusionMP.Core.Net.Protocol.Version


def encode_hello(proto: int, build_hash: str, files, name: str, password: str) -> bytes:
    files = list(files)
    out = struct.pack("<H", proto) + encode_string(build_hash) + struct.pack("<H", len(files))
    for fname, sha in files:
        out += encode_string(fname) + encode_string(sha)
    return out + encode_string(name) + encode_string(password)


# ---- protocol 2: level messages (layouts in src/FusionMP.Core/Net/LevelMessages.cs)

MSG_WELCOME, MSG_REFUSE, MSG_PLAYER_LIST, MSG_SET_READY, MSG_PING, MSG_PONG, MSG_BYE = 2, 3, 4, 5, 6, 7, 8
MSG_LEVEL_ENTER, MSG_LEVEL_LOADED, MSG_MY_PICKS, MSG_PICK_STATE, MSG_LEVEL_START, MSG_LEVEL_END, MSG_LEVEL_SOLO = 9, 10, 11, 12, 13, 14, 15
MSG_ACTION_REQUEST, MSG_ACTION_REPLY, MSG_PACKET_STATE = 24, 25, 26
MSG_CURSORS = 28
MSG_BELT_STATE, MSG_BELT_POSE = 27, 39   # host's belt messages: a scripted friend has no belt to draw and skips them
MSG_FLUSH_MARK, MSG_ANIM_BATCH, MSG_ANIM_FULL = 40, 41, 42
MSG_PAN_READY, MSG_PAN_AT, MSG_PAN_MOVE = 44, 45, 46   # the opening camera pan on the host clock (protocol 21; PanMove, the camera move, 22)
MSG_END_CUE = 43   # the host's lose or award screen (protocol 20)   # the host's animation clock (protocol 18): a scripted friend draws nothing
CURSOR_NONE, CURSOR_PLANT, CURSOR_SHOVEL, CURSOR_GLOVE, CURSOR_HAMMER = 0, 1, 2, 3, 4
PLANT, SHOVEL, COLLECT, MOVE, HAMMER, ZOMBIE = 1, 2, 3, 4, 5, 6
REASONS = ["Ok", "NoSun", "Cooling", "NotYours", "Locked", "UsedUp", "Occupied", "Refused", "Unsupported", "Stale", "Busy"]


def encode_action(seq, req, kind, ptype, extra, row, col, entity=0, facing=0) -> bytes:
    return struct.pack("<IHBiBhhIB", seq, req, kind, ptype, 1 if extra else 0, row, col, entity, facing)


def decode_action_reply(payload: bytes):
    seq, req, reason, entity = struct.unpack("<IHBI", payload)
    return seq, req, REASONS[reason], entity


def decode_packet_state(payload: bytes):
    r = _Reader(payload)
    seq = r.take("I")
    out = []
    for _ in range(r.take("H")):
        ptype, extra = r.take("i"), r.take("B")
        cost, full, cd = r.take("i"), r.take("f"), r.take("f")
        uses, max_uses, durability = r.take("iii")
        out.append({"type": ptype, "extra": bool(extra), "cost": cost, "fullCd": full, "cd": cd, "uses": uses, "maxUses": max_uses})
    r.done()
    return seq, out


def encode_ping(sent_ms: int) -> bytes:
    return struct.pack("<q", sent_ms)


def encode_set_ready(ready: bool) -> bytes:
    return struct.pack("<B", 1 if ready else 0)


def encode_bye(reason: str) -> bytes:
    return encode_string(reason)


def encode_level_loaded(seq: int, ok: bool, reason: str, unlocked) -> bytes:
    unlocked = list(unlocked)
    return (struct.pack("<IB", seq, 1 if ok else 0) + encode_string(reason)
            + struct.pack("<H", len(unlocked)) + b"".join(struct.pack("<i", p) for p in unlocked))


def encode_cursor(seq: int, x: float, y: float, item: int = 0, ptype: int = 0, colour: int = 0, card: int = 0) -> bytes:
    """FusionMP.Core.Net.Cursors from a friend: its own pointer only (the host fills in the player)."""
    return struct.pack("<IH", seq, 1) + struct.pack("<BffBiBI", 0, x, y, item, ptype, colour, card)


def encode_my_picks(seq: int, picks, ready: bool, rev: int = 0) -> bytes:
    picks = list(picks)
    out = struct.pack("<IH", seq, len(picks))
    for plant, extra in picks:
        out += struct.pack("<iB", plant, 1 if extra else 0)
    return out + struct.pack("<BH", 1 if ready else 0, rev)


class _Reader:
    def __init__(self, data: bytes):
        self.d, self.i = data, 0

    def take(self, fmt):
        v = struct.unpack_from("<" + fmt, self.d, self.i)
        self.i += struct.calcsize("<" + fmt)
        return v if len(v) > 1 else v[0]

    def string(self):
        n = self.take("H")
        s = self.d[self.i:self.i + n].decode("utf-8")
        self.i += n
        return s

    def done(self):
        if self.i != len(self.d):
            raise ValueError("trailing bytes")


def decode_welcome(payload: bytes):
    r = _Reader(payload)
    return r.string(), r.take("B")   # (session id, my id); the player list follows


def decode_level_enter(payload: bytes) -> dict:
    r = _Reader(payload)
    e = {"seq": r.take("I"), "type": r.take("i"), "number": r.take("i"), "seed": r.take("i"), "max_wave": r.take("i")}
    e["waves"] = [[r.take("ii") for _ in range(r.take("H"))] for _ in range(r.take("H"))]
    e["zombie_types"] = [r.take("i") for _ in range(r.take("H"))]
    e["total_slots"] = r.take("B")
    e["shares"] = dict(r.take("BB") for _ in range(r.take("H")))
    e["forced"] = [r.take("Bi") for _ in range(r.take("H"))]
    e["difficulty"], e["round"] = r.take("i"), r.take("i")
    e["pool"] = [r.take("i") for _ in range(r.take("H"))]
    e["host_plants"] = [r.take("i") for _ in range(r.take("H"))]
    e["pan_hold"] = bool(r.take("B"))   # protocol 21: every copy holds its time at the start of the opening pan
    r.done()
    return e


def encode_pan_ready(seq: int) -> bytes:
    return struct.pack("<I", seq)


def decode_pan_at(payload: bytes):
    r = _Reader(payload)
    v = (r.take("I"), r.take("I"))   # (level seq, host tick in ms; 0 = now)
    r.done()
    return v


def decode_pan_move(payload: bytes):
    r = _Reader(payload)
    v = (r.take("I"), r.take("I"))   # (level seq, host tick in ms when the camera moves)
    r.done()
    return v


def decode_level_end(payload: bytes):
    r = _Reader(payload)
    v = (r.take("I"), r.take("B"))
    r.done()
    return v


def decode_end_cue(payload: bytes) -> dict:
    r = _Reader(payload)
    c = {"seq": r.take("I"), "tick": r.take("I"), "kind": r.take("B"), "text": r.string()}
    c["numbers"] = [r.take("q") for _ in range(r.take("H"))]
    r.done()
    return c


def decode_seq(payload: bytes) -> int:
    return struct.unpack_from("<I", payload, 0)[0]


class FakePeer:
    def __init__(self, host: str, port: int, timeout: float = 5.0):
        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        self._buf = b""

    def send_raw(self, data: bytes) -> None:
        self.sock.settimeout(5.0)
        self.sock.sendall(data)

    def send_hello(self, proto, build_hash, files, name, password, seq=1, tick=0) -> None:
        self.send_raw(encode_frame(MSG_HELLO, seq, tick, encode_hello(proto, build_hash, files, name, password)))

    def _fill(self, n: int, deadline: float) -> None:
        while len(self._buf) < n:
            left = deadline - time.monotonic()
            if left <= 0:
                raise TimeoutError("recv_frame timed out")
            self.sock.settimeout(left)
            try:
                chunk = self.sock.recv(65536)
            except socket.timeout:
                raise TimeoutError("recv_frame timed out") from None
            if not chunk:
                raise ConnectionError("peer closed the connection")
            self._buf += chunk

    def recv_frame(self, timeout: float = 5.0):
        """Returns (type, seq, tick, payload). Raises TimeoutError; partial data is kept for the next call."""
        deadline = time.monotonic() + timeout
        self._fill(4, deadline)
        (length,) = struct.unpack_from("<I", self._buf, 0)
        if length < HEADER_REST:
            raise ValueError(f"bad frame length {length}")
        self._fill(4 + length, deadline)
        mtype, seq, tick = struct.unpack_from("<HII", self._buf, 4)
        payload = self._buf[4 + HEADER_REST:4 + length]
        self._buf = self._buf[4 + length:]
        return mtype, seq, tick, payload

    def close(self) -> None:
        try:
            self.sock.close()
        except OSError:
            pass


class LevelBot:
    """A scripted friend: joins, keeps its heartbeat, and answers a host's level like a real joiner would.

    unlocked / picks / ready: what it reports for every LevelEnter. never_load: stays silent on level messages.
    Runs on its own thread; read my_id, level_seq, ended (list of (seq, reason)), refused, error after stop().
    """

    def __init__(self, host, port, build_hash, name, password="", files=(), unlocked=(), picks=(), ready=True, never_load=False):
        self.host, self.port, self.build_hash, self.name, self.password = host, port, build_hash, name, password
        self.files, self.unlocked, self.picks, self.ready, self.never_load = list(files), list(unlocked), list(picks), ready, never_load
        self.my_id = None
        self.level_seq = None
        self.ended = []
        self.refused = None
        self.error = None
        self._stop = False
        self._thread = None
        self.peer = None
        self.shares = None
        self.started = None   # level seq started for me
        self.end_cues = []    # the host's lose and award screens, as told
        self.pan_move = None  # (level seq, host tick) the host set for the camera's own move
        self.pan_at = None    # (level seq, host tick) the host set for the opening pan
        self.replies = {}     # request id -> reason
        self.packets = []
        self._req = 0
        self._rev = 0
        self.cursor_at = None   # (x, y, item, type, colour) in world units: sent 10 times a second once the level runs

    def start(self):
        import threading
        self._thread = threading.Thread(target=self._run, daemon=True)
        self._thread.start()

    def stop(self, bye=True):
        self._stop = True
        if self._thread:
            self._thread.join(5)
        if self.peer:
            if bye:
                try:
                    self.peer.send_raw(encode_frame(MSG_BYE, 0, 0, encode_bye("bot left")))
                except OSError:
                    pass
            self.peer.close()

    def set_ready(self, ready=True):
        """The lobby Ready box, as a joiner's game sends it."""
        self.peer.send_raw(encode_frame(MSG_SET_READY, 0, 0, encode_set_ready(ready)))

    def request(self, kind, ptype=0, extra=False, row=0, col=0, entity=0) -> int:
        """Sends a play request; the reply lands in self.replies[id]."""
        self._req += 1
        self.peer.send_raw(encode_frame(MSG_ACTION_REQUEST, 0, 0, encode_action(self.level_seq, self._req, kind, ptype, extra, row, col, entity)))
        return self._req

    def cursor(self, x, y, item=CURSOR_NONE, ptype=0, colour=0):
        """Points at (x, y) in world units, holding item; None stops sending (the cursor goes after 2 s)."""
        self.cursor_at = None if x is None else (float(x), float(y), item, ptype, colour)

    def drop(self):
        """Gone without a Bye: the socket just closes, as when a game crashes."""
        self.stop(bye=False)

    def _run(self):
        try:
            self.peer = FakePeer(self.host, self.port)
            self.peer.send_hello(PROTOCOL, self.build_hash, self.files, self.name, self.password)
            next_ping = 0.0
            next_cursor = 0.0
            while not self._stop:
                now = time.monotonic()
                if self.cursor_at is not None and self.started is not None and now >= next_cursor:
                    next_cursor = now + 0.1
                    self.peer.send_raw(encode_frame(MSG_CURSORS, 0, 0, encode_cursor(self.started, *self.cursor_at)))
                if self.my_id is not None and now >= next_ping:
                    next_ping = now + 1.0
                    self.peer.send_raw(encode_frame(MSG_PING, 0, 0, encode_ping(int(now * 1000))))
                try:
                    t, _, _, p = self.peer.recv_frame(0.05)
                except TimeoutError:
                    continue
                self._handle(t, p)
        except (ConnectionError, OSError) as e:
            if not self._stop:
                self.error = str(e)

    def _handle(self, t, p):
        if t == MSG_WELCOME:
            _, self.my_id = decode_welcome(p)
        elif t == MSG_REFUSE:
            self.refused = p[0]
            self._stop = True
        elif t == MSG_LEVEL_ENTER:
            e = decode_level_enter(p)
            self.level_seq = e["seq"]
            self.shares = e["shares"]
            if not self.never_load:
                if e["pan_hold"]:   # a real friend holds its time and says so; the host waits for that
                    self.peer.send_raw(encode_frame(MSG_PAN_READY, 0, 0, encode_pan_ready(e["seq"])))
                self.peer.send_raw(encode_frame(MSG_LEVEL_LOADED, 0, 0, encode_level_loaded(e["seq"], True, "", self.unlocked)))
                self._rev += 1
                self.peer.send_raw(encode_frame(MSG_MY_PICKS, 0, 0, encode_my_picks(e["seq"], self.picks, self.ready, self._rev)))
        elif t == MSG_LEVEL_START:
            self.started = decode_seq(p)
        elif t == MSG_ACTION_REPLY:
            _, req, reason, _ = decode_action_reply(p)
            self.replies[req] = reason
        elif t in (MSG_BELT_STATE, MSG_BELT_POSE, MSG_FLUSH_MARK, MSG_ANIM_BATCH, MSG_ANIM_FULL):
            pass   # not needed by a scripted friend (its payload is not even looked at)
        elif t == MSG_PACKET_STATE:
            self.packets = decode_packet_state(p)[1]
        elif t == MSG_LEVEL_SOLO:
            self.level_seq = decode_seq(p)
        elif t == MSG_PAN_AT:
            self.pan_at = decode_pan_at(p)
        elif t == MSG_PAN_MOVE:
            self.pan_move = decode_pan_move(p)
        elif t == MSG_END_CUE:
            self.end_cues.append(decode_end_cue(p))
        elif t == MSG_LEVEL_END:
            self.ended.append(decode_level_end(p))