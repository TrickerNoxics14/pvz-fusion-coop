"""How long the friend's game stops answering while joining, leaving and joining again.  py -I tools/bot/scenarios/join_timing.py"""
import os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(os.path.dirname(HERE)), "dev"))
import sim  # noqa: E402

base, say, lvl = sim.base, sim.say, sim.lvl


class Timing(sim.Sim):
    def watch(self, label, act, seconds):
        """Runs act, then asks P2 for its status over and over: a long answer is a frozen game."""
        t0 = time.time()
        act()
        worst, ready = time.time() - t0, None
        while time.time() - t0 < seconds:
            a = time.time()
            self.level("P2")
            worst = max(worst, time.time() - a)
            if ready is None and (self.level("P2").get("mirror") or {}).get("blocksOn"):
                ready = time.time() - t0
            time.sleep(0.1)
        say(f"TIMING {label}: longest stop {worst:.2f} s; ready after {ready if ready is None else round(ready, 1)} s")

    def run(self, _):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2", "-AllowOthers")
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise sim.Failure(f"launch refused (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.watch("first join", lambda: self.join("P2"), 40)
        self.call("P2", "lobby-open")
        self.watch("leave", lambda: self.call("P2", "leave"), 6)
        self.watch("join again", lambda: self.join("P2"), 8)
        self.assert_isolated(["P1", "P2"])


if __name__ == "__main__":
    sim.Sim = Timing
    sys.exit(sim.main(["-c", "friend"]))
