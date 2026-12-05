"""Screenshots of shooter levels in one test copy.  py -I tools/probe/shoot_shots.py 40 113 ..."""
import os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(HERE), "dev"))
import sim  # noqa: E402

base, say = sim.base, sim.say


class Shots(sim.Sim):
    todo = []

    def run(self, _):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1", "-AllowOthers")
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise sim.Failure(f"launch refused (exit {code})")
        self.setup()
        for n in self.todo:
            try:
                self.call("P1", "enter-level", type=1, number=n, timeout_s=45)
                time.sleep(5)
                self.call("P1", "screenshot", path=os.path.join(self.out, f"{n}-a.png"))
                time.sleep(1)
                if self.level("P1").get("onCardScreen"):
                    for t in (0, 1, 3):
                        self.soft("pick", lambda t=t: self.call("P1", "pick", plant=t, extra=False))
                    self.soft("start", lambda: self.call("P1", "start"))
                time.sleep(12)
                self.call("P1", "screenshot", path=os.path.join(self.out, f"{n}-b.png"))
                time.sleep(1)
                say(f"shot {n} {self.level('P1').get('gameStatus')}")
            except Exception as e:  # noqa: BLE001
                say(f"level {n}: {str(e)[:120]}")
            self.soft("to menu", lambda: self.call("P1", "to-menu"))
            time.sleep(2)
        self.assert_isolated(["P1"])


if __name__ == "__main__":
    if os.path.exists(base.DIRTY_FLAG):
        sys.exit("REFUSED: dirty flag")
    Shots.todo = [int(x) for x in sys.argv[1:]]
    sim.COPIES[:] = ["P1"]
    sim.Sim = Shots
    sys.exit(sim.main(["-c", "wait 0"]))
