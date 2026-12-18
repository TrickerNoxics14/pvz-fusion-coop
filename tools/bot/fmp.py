"""Bot client for FusionMP test copies. Stdlib only; run with python -I."""
import json
import os
import subprocess
import time

_TOOLS = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
_LAUNCH = os.path.join(_TOOLS, "launch.ps1")


class Copy:
    def __init__(self, id):
        self.id = id
        self.path = "\\\\.\\pipe\\FusionMP-" + id
        self._n = 0

    def call(self, cmd, **args):
        """One request per connection. Returns the response data; raises RuntimeError on ok:false."""
        self._n += 1
        req = {"id": self._n, "cmd": cmd, "args": args}
        # The server serves one client at a time, so retry briefly while it re-arms for the next one.
        deadline = time.time() + 10
        while True:
            try:
                f = open(self.path, "r+b", buffering=0)
                break
            except OSError:
                if time.time() > deadline:
                    raise
                time.sleep(0.2)
        with f:
            f.write((json.dumps(req) + "\n").encode("utf-8"))
            buf = b""
            while not buf.endswith(b"\n"):
                chunk = f.read(4096)
                if not chunk:
                    break
                buf += chunk
        if not buf:
            raise RuntimeError(self.id + ": no response to " + cmd)
        resp = json.loads(buf.decode("utf-8"))
        if resp.get("id") != self._n:
            raise RuntimeError("response id mismatch: %r" % resp)
        if not resp.get("ok"):
            raise RuntimeError("%s %s failed: %s" % (self.id, cmd, resp.get("error")))
        return resp.get("data") or {}


def wait_for(copy, predicate, timeout_s=30, interval_s=0.5):
    """Polls copy.call('status') until predicate(status) is truthy; returns that status or raises TimeoutError."""
    end = time.time() + timeout_s
    last = None
    while time.time() < end:
        try:
            last = copy.call("status")
            if predicate(last):
                return last
        except (OSError, RuntimeError) as e:
            last = str(e)
        time.sleep(interval_s)
    raise TimeoutError("wait_for timed out on %s; last status: %r" % (copy.id, last))


def _pwsh(*args):
    r = subprocess.run(["pwsh", "-NoProfile", "-File", _LAUNCH, *args], capture_output=True, text=True)
    if r.returncode != 0:
        raise RuntimeError("launch.ps1 failed (%d): %s%s" % (r.returncode, r.stdout, r.stderr))
    return r.stdout


def launch(ids):
    # FUSIONMP_MIN_FREE_GB lowers launch.ps1's free-memory gate for one run (owner's OK needed when other games are open).
    extra = ["-MinFreeGB", os.environ["FUSIONMP_MIN_FREE_GB"]] if os.environ.get("FUSIONMP_MIN_FREE_GB") else []
    return _pwsh("-Copies", ",".join(ids), *extra)


def kill():
    return _pwsh("-Kill")


def assert_isolated(copy):
    """Raises RuntimeError unless the copy's save isolation is applied and the owner-folder alarm counter is 0. Returns the status."""
    st = copy.call("status")
    iso = st.get("isolation") or {}
    if not iso.get("applied"):
        raise RuntimeError("%s: save isolation NOT applied (dataPath=%r)" % (copy.id, iso.get("dataPath")))
    if iso.get("alarms", 0) > 0:
        raise RuntimeError("%s: OWNER SAVE FOLDER ALARM: %d write(s) seen" % (copy.id, iso["alarms"]))
    return st
