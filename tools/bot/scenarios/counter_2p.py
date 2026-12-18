"""Does the zombie counter on the friend follow the host's? Samples both HUD counters once a second in one level.
  py -I tools/bot/scenarios/counter_2p.py 1:124        (level type:number; default Whack-a-Zombie 2)
Writes counter-samples.json to the run folder: t, wave/max wave, the host's and friend's shown counter, zombies alive.
"""
import json, os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(os.path.dirname(HERE)), "dev"))
import sim  # noqa: E402

base, say = sim.base, sim.say


class Counter(sim.Sim):
    kind, number = 1, 124

    def run(self, _):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2", "-AllowOthers")
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise sim.Failure(f"launch refused (exit {code})")
        self.setup()
        self.do_host([])
        end = time.time() + 60
        while time.time() < end and not (self.level("P2").get("mirror") or {}).get("blocksOn"):
            time.sleep(1.0)
        self.call("P1", "enter-level", type=self.kind, number=self.number, timeout_s=60)
        time.sleep(5)
        rows = []
        t0 = time.time()
        while time.time() - t0 < 150:
            time.sleep(1.0)
            try:
                a, b = self.call("P1", "lawn"), self.call("P2", "lawn")
            except Exception as e:  # noqa: BLE001
                say(f"  sample failed: {e}")
                break
            row = {"t": round(time.time() - t0, 1), "status": [a.get("status"), b.get("status")],
                   "shown": [a.get("zombieCountShown"), b.get("zombieCountShown")],
                   "zombies": [len(a.get("zombies") or []), len(b.get("zombies") or [])]}
            rows.append(row)
            if a.get("status") != "InGame":
                break
        with open(os.path.join(self.out, "counter-samples.json"), "w", encoding="utf-8") as f:
            json.dump(rows, f, indent=1)
        diff = [r for r in rows if r["shown"][0] != r["shown"][1]]
        say(f"samples {len(rows)}, counter differs in {len(diff)}")
        for r in diff[:15]:
            say("  DIFF " + json.dumps(r))
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(["P1", "P2"])


if __name__ == "__main__":
    if len(sys.argv) > 1:
        Counter.kind, Counter.number = map(int, sys.argv[1].split(":"))
    sim.Sim = Counter
    sys.exit(sim.main(["-c", "friend"]))
