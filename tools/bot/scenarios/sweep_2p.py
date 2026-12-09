"""One short two-copy round of each mode: does it start for both, do the lawns agree, can the friend plant.
  py -I tools/bot/scenarios/sweep_2p.py 0:1,1:1,3:1        (level type:number)
Types: 0 Adventure, 1 Challenge, 2 Puzzle, 3 Survival.
"""
import json, os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(os.path.dirname(HERE)), "dev"))
import sim  # noqa: E402

base, say, play = sim.base, sim.say, sim.play


class Sweep(sim.Sim):
    todo = []

    def lawn(self, c):
        v = self.call(c, "lawn")
        return (sorted((p.get("type"), round(p.get("x", 0)), round(p.get("y", 0))) for p in v.get("plants") or []),
                len(v.get("zombies") or []), len(v.get("gridItems") or []), v.get("status"))

    def one(self, kind, n):
        row = {"type": kind, "n": n}
        self.call("P1", "enter-level", type=kind, number=n, timeout_s=60)
        time.sleep(5)
        p1 = self.level("P1")
        if not p1.get("onCardScreen"):
            # Some levels open on a picker first (The Gods Evolved: Fruit Ninja's rounds, It Takes Two's modes): take the
            # leftmost option, as a player would, so the level and the co-op start (sweep 2026-12-08, 1-202 and 1-203).
            row["option"] = self.pick_option("P1")
            if row["option"]:
                time.sleep(5)
                p1 = self.level("P1")
        row["card_screen"] = p1.get("onCardScreen")
        if p1.get("onCardScreen"):
            library = p1.get("library") or []
            for i, c in ((0, "P2"), (1, "P1")):
                for t in library[i::2][:2]:
                    self.soft("pick", lambda c=c, t=t: self.call(c, "pick", plant=t, extra=False))
                    time.sleep(0.4)
            time.sleep(1.0)
            self.soft("ready", lambda: self.call("P2", "start"))
            time.sleep(1.0)
            self.soft("start", lambda: self.call("P1", "start"))
        end = time.time() + 30
        while time.time() < end and not (self.level("P2").get("mirror") or {}).get("friendOn"):
            time.sleep(1.0)
        row["friendOn"] = (self.level("P2").get("mirror") or {}).get("friendOn")
        time.sleep(3)
        self.soft("sun", lambda: self.call("P1", "set-sun", sun=3000))
        time.sleep(1)
        # The friend's first card on a few cells.
        cards = [k for k in self.call("P2", "bank").get("cards") or [] if k]
        row["cards"] = [len([k for k in self.call(c, "bank").get("cards") or [] if k]) for c in ("P1", "P2")]
        row["friendPlanted"] = None
        if cards and row["friendOn"]:
            before = len(self.play("P1").get("plants") or [])
            k = next((q for q in cards if q["cd"] >= q["fullCd"]), cards[0])
            for r, c in ((1, 3), (0, 4), (3, 2)):
                self.click("P2", k["x"], k["y"], wait=0.6)
                self.click("P2", play.COL_X(c), play.ROW_Y(r), wait=1.0)
                if len(self.play("P1").get("plants") or []) > before:
                    break
            row["friendPlanted"] = len(self.play("P1").get("plants") or []) > before
            row["replies"] = self.play("P2").get("replies")
        self.call("P1", "timescale", value=3.0)
        time.sleep(10)
        self.call("P1", "timescale", value=1.0)
        time.sleep(3)
        a, b = self.lawn("P1"), self.lawn("P2")
        row["same"] = a[0] == b[0] and abs(a[1] - b[1]) <= 1 and a[2] == b[2]
        if not row["same"]:
            row["host"], row["friend"] = [a[0][:8], a[1], a[2]], [b[0][:8], b[1], b[2]]
        row["status"] = [a[3], b[3]]
        m = self.level("P2").get("mirror") or {}
        h = self.level("P1").get("mirror") or {}
        row["sync"] = [m.get("mismatchesSent"), h.get("hostMismatches"), m.get("failedCreates")]
        self.shots(f"{kind}-{n}")
        say("ROW " + json.dumps(row))

    def pick_option(self, c):
        """The leftmost shown "Select" button on c's screen, clicked; its path, or None. The label is not what takes the
        click: the nearest object above it that does (MultipleChoiceMenu: the whole option card, Option(Clone), 3 up)."""
        dump = os.path.join(self.out, f"ui-{c}-{time.strftime('%H%M%S')}.json")
        try:
            self.call(c, "dump-ui", path=dump)
            with open(dump, encoding="utf-8") as f:
                nodes = json.load(f).get("nodes") or []
        except Exception as ex:
            say(f"  option picker: no UI dump ({ex})")
            return None
        hits = sorted((n for n in nodes if n.get("active") and str(n.get("text") or "").strip() == "Select"), key=lambda n: (n.get("pos") or [0])[0])
        for n in hits:
            path = n["path"]
            parts = path.split("/")
            for target in ("/".join(parts[:k]) for k in range(len(parts), max(len(parts) - 5, 1), -1)):
                try:
                    self.call(c, "click", path=target)
                    say(f"  option picker: clicked {target}")
                    return target
                except Exception:
                    pass
        return None

    def run(self, _):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2", "-AllowOthers")
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise sim.Failure(f"launch refused (exit {code})")
        self.setup()
        self.do_host([])
        end = time.time() + 60   # the friend's patches go in over the first seconds
        while time.time() < end and not (self.level("P2").get("mirror") or {}).get("blocksOn"):
            time.sleep(1.0)
        for kind, n in self.todo:
            try:
                self.one(kind, n)
            except Exception as e:  # noqa: BLE001
                say("ROW " + json.dumps({"type": kind, "n": n, "error": str(e)[:200]}))
                self.soft("shot", lambda: self.shots(f"{kind}-{n}-error"))
            self.soft("to menu", lambda: self.call("P1", "to-menu"))
            time.sleep(6)
        self.assert_isolated(["P1", "P2"])


if __name__ == "__main__":
    Sweep.todo = [tuple(map(int, x.split(":"))) for x in sys.argv[1].split(",")]
    sim.Sim = Sweep
    sys.exit(sim.main(["-c", "friend"]))
