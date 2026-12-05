"""The Gods levels in two test copies: the host picks, the friend gets the same cards, upgrades and uses the glove,
and both lawns must agree.   py -I tools/bot/scenarios/gods_2p.py [40,72,...]
"""
import json, os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(os.path.dirname(HERE)), "dev"))
import sim  # noqa: E402

base, say = sim.base, sim.say
ALL = [40, 72, 84, 88, 113, 121, 41, 73, 85, 130, 159, 170]


class Gods(sim.Sim):
    todo = ALL

    def cards(self, c):
        return [(k["plantType"], k["cost"]) for k in self.call(c, "bank").get("cards") or [] if k]

    def plants(self, c):
        return sorted((p["type"], p["row"], p["col"]) for p in self.play(c).get("plants") or [])

    def one(self, n):
        row = {"n": n}
        self.call("P1", "enter-level", type=1, number=n, timeout_s=60)
        time.sleep(4)
        row["library"] = self.level("P1").get("library")
        self.shots(f"{n}-picking")
        for t in row["library"] or []:
            self.soft("pick", lambda t=t: self.call("P1", "pick", plant=t, extra=False))
            time.sleep(0.3)
        time.sleep(1.0)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn"), 60)
        time.sleep(6)
        self.call("P1", "set-sun", sun=3000)
        time.sleep(1)
        row["cards"] = [self.cards("P1"), self.cards("P2")]
        # The friend presses its first upgrade card.
        before = self.cards("P1")
        k = next((q for q in self.call("P2", "bank").get("cards") or [] if q), None)
        if k:
            self.call("P2", "fake-click", x=k["x"], y=k["y"])
            time.sleep(3)
        row["afterUpgrade"] = [self.cards("P1"), self.cards("P2")]
        row["upgraded"] = before != row["afterUpgrade"][0]
        plants = self.play("P2").get("plants") or []
        taken = {(q["row"], q["col"]) for q in plants}
        row["glove"] = None
        for q in plants:
            col = next((c for c in (4, 5, 3) if (q["row"], c) not in taken), None)
            if col is None:
                continue
            self.call("P2", "play-move", id=q["id"], row=q["row"], col=col)
            time.sleep(2)
            row["glove"] = any(p == (q["type"], q["row"], col) for p in self.plants("P1"))
            if row["glove"]:
                break
        self.call("P1", "timescale", value=4.0)
        time.sleep(10)
        self.call("P1", "timescale", value=1.0)
        time.sleep(3)
        row["lawnSame"] = self.plants("P1") == self.plants("P2")
        if not row["lawnSame"]:
            row["lawns"] = [self.plants("P1"), self.plants("P2")]
        row["cardsSame"] = self.cards("P1") == self.cards("P2")
        row["status"] = [self.level("P1").get("gameStatus"), self.level("P2").get("gameStatus")]
        row["replies"] = self.play("P2").get("replies")
        self.shots(f"{n}")
        say("ROW " + json.dumps(row))
        self.call("P1", "to-menu")
        time.sleep(5)

    def run(self, _):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2", "-AllowOthers")
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise sim.Failure(f"launch refused (exit {code})")
        self.setup()
        self.do_host([])
        for n in self.todo:
            try:
                self.one(n)
            except Exception as e:  # noqa: BLE001
                say(f"ROW {{\"n\": {n}, \"error\": {json.dumps(str(e)[:200])}}}")
                self.soft("shot", lambda: self.shots(f"{n}-error"))
                self.soft("to menu", lambda: self.call("P1", "to-menu"))
                time.sleep(8)
        self.assert_isolated(["P1", "P2"])


if __name__ == "__main__":
    if len(sys.argv) > 1:
        Gods.todo = [int(x) for x in sys.argv[1].split(",")]
    sim.Sim = Gods
    sys.exit(sim.main(["-c", "friend"]))
