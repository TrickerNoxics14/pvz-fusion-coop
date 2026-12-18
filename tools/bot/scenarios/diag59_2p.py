"""Diagnosis (2026-12-11): why the friend's glove moves on challenge 59 are refused (Occupied). Enters the level as trial_2p
does, then asks the game, per cell, whether a Peashooter is placeable (CheckBox) on the host, and which plants are there."""
import json, os, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE)); sys.path.insert(0, HERE)
import trial_2p  # noqa: E402
base = trial_2p.base
say, check, until = base.say, base.check, base.until


class Diag(trial_2p.Trial):
    def one(self, n):
        self.call("P1", "enter-level", type=1, number=n, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        time.sleep(1.5)
        for c, wanted in (("P1", (1, 3)), ("P2", (0, 5))):
            for t in wanted:
                try: self.call(c, "pick", plant=t, extra=False)
                except Exception: pass
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 10)
        self.call("P1", "start")
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 45)
        time.sleep(3)
        self.call("P1", "set-sun", sun=9999)
        rows = {}
        for r in range(5):
            line = []
            for c in range(9):
                ok = self.call("P1", "can-plant", type=0, row=r, col=c).get("ok")
                cell = self.call("P1", "cell", row=r, col=c)
                plants = [q.get("type") for q in cell.get("plants") or [] if q]
                line.append(("P" if ok else "-") + (str(plants) if plants else ""))
            rows[r] = line
        for r in range(5):
            say(f"      row {r}: " + " | ".join(f"{i}:{v}" for i, v in enumerate(rows[r])))
        lvl = self.level("P1")
        say(f"      level: {json.dumps(lvl, default=str)[:400]}")
        self.call("P1", "to-menu")
        return {"n": n, "rows": rows}


def main(argv=None):
    trial_2p.Trial = Diag
    return trial_2p.main(["--only", "59", "--real"] + (["--allow-others"] if "--allow-others" in sys.argv else []))


if __name__ == "__main__":
    sys.exit(main())
