"""Which minigames, puzzles and survival levels does a host get co-op in? Opens each in one hosting test copy and
reads the mod's own decision from its log.

  py -I tools/probe/scan_levels.py
"""
import glob, json, os, re, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(HERE), "dev"))
import sim  # noqa: E402

base, say, lvl = sim.base, sim.say, sim.lvl
OUT = os.path.join(base.ROOT, "scan-levels.json")


def newest_log():
    return max(glob.glob(os.path.join(base.ROOT, "P1", "UserData", "FusionMP", "logs", "*.log")), key=os.path.getmtime)


class Scan(sim.Sim):
    def run(self, _):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1", "-AllowOthers")
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise sim.Failure(f"launch refused (exit {code})")
        self.setup()
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        result = []
        done = {}
        if os.path.exists(OUT):
            with open(OUT, encoding="utf-8") as f:
                result = json.load(f)
            done = {(x["type"], x["n"]) for x in result}
        buttons = self.call("P1", "menu-buttons")["buttons"]
        for kind in (1, 2, 3):
            seen = {}
            for b in buttons:
                if b["type"] == kind and (kind, b["number"]) not in done:
                    seen.setdefault(b["number"], {"n": b["number"], "name": b["text"]})
            levels = [seen[n] for n in sorted(seen)]
            say(f"type {kind}: {len(levels)} more levels from the menu buttons")
            for d in levels:
                n = d["n"]
                path = newest_log()
                at = os.path.getsize(path)
                row = {"type": kind, "n": n, "name": d.get("name"), "result": "did not open"}
                try:
                    self.call("P1", "enter-level", type=kind, number=n, timeout_s=30)
                    end = time.time() + 8
                    while time.time() < end:
                        with open(newest_log(), "rb") as f:
                            f.seek(at if newest_log() == path else 0)
                            text = f.read().decode("utf-8", "replace")
                        solo = re.search(r"host plays alone \((.*?)\)", text)
                        together = re.search(r"level \d+: enter type=", text)
                        if solo or together:
                            row["result"] = "solo: " + solo.group(1) if solo else "co-op"
                            break
                        time.sleep(0.5)
                    else:
                        row["result"] = "no decision"
                except Exception as e:  # noqa: BLE001
                    row["result"] = "did not open: " + str(e)[:80]
                result.append(row)
                with open(OUT, "w", encoding="utf-8") as f:
                    json.dump(result, f, ensure_ascii=False, indent=1)
                self.soft("to menu", lambda: self.call("P1", "to-menu"))
                time.sleep(0.5)
        self.assert_isolated(["P1"])


if __name__ == "__main__":
    if os.path.exists(base.DIRTY_FLAG):
        sys.exit("REFUSED: dirty flag")
    sim.COPIES[:] = ["P1"]
    sim.Sim = Scan
    sys.exit(sim.main(["-c", "wait 0"]))
