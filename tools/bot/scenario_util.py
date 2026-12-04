"""Helpers for the end-to-end scenarios: pure checks plus one guarded process kill. Stdlib only."""
import ctypes
import json
import os
import struct
from ctypes import wintypes

MSG_REFUSE = 3
REASON_SESSION_FULL = 4  # RefuseReason.SessionFull in src/FusionMP.Core/Net/Messages.cs
REASON_NAME_TAKEN = 2  # RefuseReason.NameTaken


# Exact copies of src/FusionMP.Core/Session/UserText.cs; a unit test compares them with the source.
def text_wrong_password():
    return "Wrong password."


def text_name_taken(name):
    return f'Someone in this session already uses the name "{name}".'


def text_unreachable(ip, port):
    return (f"Couldn't reach {ip}:{port}. Check the host's Radmin IP, that the host pressed Host, "
            "and that Windows Firewall allows PvZ Fusion.")


def text_port_in_use(port):
    return f"Port {port} is already in use. Close the other game or pick another port."


# ---- bot status ----

def lobby_status(status):
    """The status line the player sees on the lobby screen, or None while the lobby is closed."""
    return (status.get("lobby") or {}).get("status")


def host_fields(status):
    """(host port, host password) as the lobby screen shows them. Raises when it shows none (lobby closed, older mod)."""
    lobby = status.get("lobby") or {}
    if "hostPort" not in lobby or "hostPassword" not in lobby:
        raise ValueError(f"the lobby status has no host fields (lobby open: {lobby.get('open')}); is the mod deployed?")
    return lobby["hostPort"], lobby["hostPassword"]


def players_of(status):
    """[(id, name, ready)] by id, or None when this copy is not in a session (a lost join keeps its old list)."""
    in_session = status.get("role") == "host" or (status.get("role") == "join" and status.get("state") == "InLobby")
    if not in_session:
        return None
    return sorted((p["id"], p["name"], bool(p["ready"])) for p in status.get("players") or [])


def session_problem(statuses, names, ready=False):
    """statuses: {copy: status}. names: {copy: player name} for every copy that must be in the one session.
    None when they all report exactly those players, else what is wrong. ready=True also needs everyone ready."""
    views = {}
    for copy in names:
        status = statuses.get(copy)
        if status is None:
            return f"{copy}: no status"
        view = players_of(status)
        if view is None:
            return f"{copy}: not in a session (role={status.get('role')} state={status.get('state')})"
        views[copy] = view
    first_copy = next(iter(names))
    first = views[first_copy]
    for copy, view in views.items():
        if view != first:
            return f"{copy} sees {view} but {first_copy} sees {first}"
    got = [name for _, name, _ in first]
    if sorted(got) != sorted(names.values()):
        return f"players are {got}, expected {sorted(names.values())}"
    ids = [i for i, _, _ in first]
    if len(set(ids)) != len(ids) or not set(ids) <= {0, 1, 2, 3, 4, 5}:
        return f"ids must be unique and within 0-5, got {ids}"
    sessions = {statuses[copy].get("sessionId") for copy in names}
    if len(sessions) != 1 or not all(sessions):
        return f"session ids differ or are empty: {sessions}"
    by_name = {name: i for i, name, _ in first}
    for copy, name in names.items():
        status = statuses[copy]
        if status.get("myId") != by_name[name]:
            return f"{copy}: myId={status.get('myId')} but {name} has id {by_name[name]}"
        if (status.get("role") == "host") != (by_name[name] == 0):
            return f"{copy}: role={status.get('role')} with id {by_name[name]} (the host, and only the host, is id 0)"
    if ready and not all(r for _, _, r in first):
        return f"not everyone is ready: {first}"
    return None


# ---- wire ----

def parse_refuse(payload):
    """Refuse payload: u8 reason, u16 byte length, UTF-8 detail."""
    if len(payload) < 3:
        raise ValueError("Refuse payload too short")
    (length,) = struct.unpack_from("<H", payload, 1)
    if len(payload) != 3 + length:
        raise ValueError("Refuse payload length mismatch")
    return payload[0], payload[3:].decode("utf-8")


# ---- this run's log files ----

def snapshot_logs(root, copies):
    """{path: size} of every .jsonl in each copy's FusionMP log folder (a folder that does not exist yet is empty)."""
    found = {}
    for copy in copies:
        folder = os.path.join(root, copy, "UserData", "FusionMP", "logs")
        if not os.path.isdir(folder):
            continue
        for name in os.listdir(folder):
            if name.lower().endswith(".jsonl"):
                path = os.path.join(folder, name)
                found[path] = os.path.getsize(path)
    return found


def new_logs(before, after):
    """Files that are new or grew between two snapshots (empty files hold nothing to merge)."""
    return sorted(path for path, size in after.items() if size > before.get(path, 0))


def copies_without_logs(root, copies, files):
    return [c for c in copies
            if not any(path_is_under(f, os.path.join(root, c)) for f in files)]


# ---- owner save ----

def owner_save_unchanged(exit_code, output):
    return exit_code == 0 and any(line.strip() == "OWNER SAVE UNCHANGED" for line in output.splitlines())


# ---- killing one test copy ----

def pick_pid(pids_json, copy_id):
    """(pid, start FILETIME) of one copy from launch.ps1's pids.json."""
    data = json.loads(pids_json)
    entries = data if isinstance(data, list) else [data]
    hits = [e for e in entries if isinstance(e, dict) and e.get("copy") == copy_id]
    if len(hits) != 1:
        raise ValueError(f"expected exactly one entry for {copy_id} in pids.json, found {len(hits)}")
    return int(hits[0]["pid"]), int(hits[0]["start"])


def path_is_under(path, folder):
    child = os.path.normcase(os.path.abspath(path))
    parent = os.path.normcase(os.path.abspath(folder)).rstrip("\\/") + os.sep
    return child.startswith(parent)


def kill_target_problem(exe_path, created, expected_start, folder):
    """Why this process must NOT be killed, or None."""
    if not path_is_under(exe_path, folder):
        return f"its program is {exe_path}, which is not under {folder}"
    if created != expected_start:
        return f"it started at {created}, not at {expected_start} as recorded (the pid was reused)"
    return None


def _kernel32():
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    k.OpenProcess.restype = wintypes.HANDLE
    k.QueryFullProcessImageNameW.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR,
                                             ctypes.POINTER(wintypes.DWORD)]
    k.QueryFullProcessImageNameW.restype = wintypes.BOOL
    k.GetProcessTimes.argtypes = [wintypes.HANDLE] + [ctypes.POINTER(wintypes.FILETIME)] * 4
    k.GetProcessTimes.restype = wintypes.BOOL
    k.TerminateProcess.argtypes = [wintypes.HANDLE, wintypes.UINT]
    k.TerminateProcess.restype = wintypes.BOOL
    k.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    k.WaitForSingleObject.restype = wintypes.DWORD
    k.CloseHandle.argtypes = [wintypes.HANDLE]
    k.CloseHandle.restype = wintypes.BOOL
    return k


def kill_verified(pid, expected_start, folder, wait_ms=30000):
    """Terminates pid only if its program is under folder and its creation time is expected_start.
    Checks and kill use one process handle, so a reused pid cannot be hit. Returns the program path."""
    k = _kernel32()
    # PROCESS_TERMINATE | PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE
    handle = k.OpenProcess(0x0001 | 0x1000 | 0x00100000, False, pid)
    if not handle:
        raise RuntimeError(f"cannot open pid {pid}: Windows error {ctypes.get_last_error()}")
    try:
        if k.WaitForSingleObject(handle, 0) == 0:
            raise RuntimeError(f"pid {pid} had already exited before it was killed")
        buf = ctypes.create_unicode_buffer(32768)
        size = wintypes.DWORD(len(buf))
        if not k.QueryFullProcessImageNameW(handle, 0, buf, ctypes.byref(size)):
            raise RuntimeError(f"cannot read the program path of pid {pid}: Windows error {ctypes.get_last_error()}")
        times = [wintypes.FILETIME() for _ in range(4)]
        if not k.GetProcessTimes(handle, *[ctypes.byref(t) for t in times]):
            raise RuntimeError(f"cannot read the start time of pid {pid}: Windows error {ctypes.get_last_error()}")
        created = (times[0].dwHighDateTime << 32) | times[0].dwLowDateTime
        problem = kill_target_problem(buf.value, created, expected_start, folder)
        if problem:
            raise RuntimeError(f"refusing to kill pid {pid}: {problem}")
        if not k.TerminateProcess(handle, 1):
            raise RuntimeError(f"cannot kill pid {pid}: Windows error {ctypes.get_last_error()}")
        if k.WaitForSingleObject(handle, wait_ms) != 0:
            raise RuntimeError(f"pid {pid} did not exit within {wait_ms} ms")
        return buf.value
    finally:
        k.CloseHandle(handle)


def wait_for(ask, done, timeout=60.0, sleep=0.5, clock=None, what="condition"):
    """Calls ask() until done(result) is true. Errors from ask() (a copy busy loading a level, a pipe timeout)
    are tolerated until the timeout; then TimeoutError names what was awaited, the last value and the last error."""
    import time as _time
    clock = clock or _time.monotonic
    end = clock() + timeout
    last, err = None, None
    while True:
        try:
            last = ask()
            err = None
            if done(last):
                return last
        except Exception as e:  # noqa: BLE001 - any failure of one poll is retried
            err = e
        if clock() >= end:
            raise TimeoutError(f"timed out waiting for {what}; last value {last!r}; last error {err!r}")
        if sleep:
            _time.sleep(sleep)