"""Catch-up probes (plan Task 1) on one test copy's private save. Writes what each step changed.

  py -I tools/probe/probe_progress.py STEP...    steps: p1 p2 p3 p4 reload
"""
import json, os, shutil, sys
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(HERE), "dev"))
import sim  # noqa: E402

base, say = sim.base, sim.say
SAVE = r"C:\Games\PvZF_MP\P1\UserData\FusionMP\TestSave\playerData.json"
OUT = r"C:\Games\PvZF_MP\probe-progress"


def data():
    with open(SAVE, encoding="utf-8-sig") as f:
        return json.load(f)


def diff(a, b, path=""):
    if isinstance(a, dict) and isinstance(b, dict):
        out = []
        for k in sorted(set(a) | set(b)):
            out += diff(a.get(k), b.get(k), f"{path}.{k}" if path else k)
        return out
    return [] if a == b else [f"{path}: {str(a)[:90]} -> {str(b)[:90]}"]


def brief(p):
    return f"round {p['round']} current {p['current']} done {len(p['done'])}:{p['done'][:50]} unlocked {len(p['unlocked'])}"


class Probe(sim.Sim):
    steps = []

    def bot(self, cmd, **kw):
        return self.call("P1", cmd, **kw)

    def run(self, _):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1", "-AllowOthers")
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise sim.Failure(f"launch refused (exit {code})")
        self.setup()
        for s in self.steps:
            say(f"== {s}")
            getattr(self, s)()
        self.assert_isolated(["P1"])

    def show(self, label):
        p = self.bot("progress")
        say(f"   {label}: {brief(p)}")
        return p

    def p1(self):
        p = self.show("start")
        say(f"   path {p['path']} length {p['length']}")
        for current, upto in ((3, 2), (10, 9), (24, 23), (45, 44)):
            q = self.bot("progress-set", current=current, done=",".join(map(str, range(1, upto + 1))))
            say(f"   set current {current} done 1-{upto}: unlocked {len(q['unlocked'])} {q['unlocked']}")
        self.bot("progress-load")
        self.show("reloaded (nothing saved)")

    def p2(self):
        a = data(); self.bot("progress-save"); b = data()
        say("   save with nothing changed: " + json.dumps(diff(a, b)))
        p = self.show("before change")
        self.bot("progress-set", current=p["current"] + 5, done=",".join(map(str, range(1, p["current"] + 5))))
        c = data(); say("   changed in memory, file untouched: " + str(diff(b, c) == []))
        self.bot("progress-save"); d = data()
        say("   save after change: " + json.dumps(diff(b, d)))
        self.show("after save")

    def p4(self):
        keep = SAVE + ".probe"
        shutil.copy2(SAVE, keep)
        before = self.show("file state")
        self.bot("progress-set", current=44, done=",".join(map(str, range(1, 44))))
        self.bot("progress-save")
        shutil.copy2(keep, SAVE); os.remove(keep)
        self.show("file restored, memory not yet")
        after = self.bot("progress-load")
        say(f"   after load: {brief(after)}; memory restored: {after['current'] == before['current'] and after['done'] == before['done'] and after['unlocked'] == before['unlocked']}")

    def p3(self):
        import time
        p = self.show("after restart")
        n, before = p["current"], data()
        self.bot("enter-level", type=0, number=n, timeout_s=60)
        time.sleep(3)
        for pick in (0, 1):
            self.soft("pick", lambda: self.bot("pick", plant=pick, extra=False))
        self.do_start([])
        say(f"   level {n} running: {self.level('P1').get('gameStatus')}")
        self.bot("timescale", value=4.0)
        end = time.time() + 420
        while time.time() < end and not self.bot("lawn").get("prizes"):
            self.soft("kill", lambda: self.bot("kill-zombies"))
            time.sleep(1.0)
        prize = self.bot("lawn")["prizes"][0]
        self.bot("timescale", value=1.0)
        self.bot("fake-click", x=prize["x"], y=prize["y"])
        time.sleep(15)
        self.show("after the win")
        say("   file changes from winning: " + json.dumps(diff(before, data())))

    def reload(self):
        self.show("at start")


if __name__ == "__main__":
    if os.path.exists(base.DIRTY_FLAG):
        sys.exit("REFUSED: dirty flag")
    Probe.steps = sys.argv[1:]
    sim.COPIES[:] = ["P1"]
    sim.Sim = Probe
    sys.exit(sim.main(["-c", "wait 0"]))
