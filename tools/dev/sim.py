"""Set up a situation in the game and take pictures of it. Developer tool: test copies only (private saves), never
part of the mod that players get. Every run closes the copies again and checks your real save is unchanged.

  py -I tools/dev/sim.py SCRIPT.txt
  py -I tools/dev/sim.py -c "level 2; pick 0; start; sun 5000; plant 0 2 2; zombie 0 2; wait 2; shot"

One command per line (or separated by ;). # starts a comment. p2 = the friend's copy.
  friend                 two copies in one session (put it first)
  host                   one copy that is hosting (needed for host options without a friend)
  fusions on|off         the host's "All fusions" option
  lobby [p2]             open the multiplayer screen
  settings [p2]          open the main menu's Settings screen
  level N [challenge]    enter level N (Adventure, or a challenge)
  pick PLANT [extra] [p2]   put a card in the bank (extra = the expensive copy)
  start                  press Let's Rock (and Ready for the friend)
  sun N                  set the sun
  plant TYPE ROW COL     put a plant on the lawn (the game's own call, free)
  zombie TYPE ROW        send a zombie in at the right edge
  speed X                game speed (1 = normal, 0 = frozen)
  wait SECONDS
  click X Y [p2]         a real click at a world point; card N [p2] clicks the card of plant N
  cell ROW COL [p2]      a real click on a lawn cell (day levels)
  point X Y [p2]         hold the pointer somewhere
  shot [NAME]            screenshot (both copies side by side with a friend)
  bot [p2] CMD k=v ...   any test command, prints the answer
"""
import datetime
import json
import os
import shutil
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
SCEN = os.path.join(os.path.dirname(HERE), "bot", "scenarios")
sys.path.insert(0, os.path.dirname(SCEN))
sys.path.insert(0, SCEN)
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, Failure = base.say, base.Failure


def parse(text):
    out = []
    for line in text.replace(";", "\n").splitlines():
        words = line.split("#")[0].split()
        if words:
            out.append(words)
    return out


def number(s):
    return float(s) if "." in s else int(s)


class Sim(play.Play):
    friend = False
    hosting = False
    shots_taken = 0

    def who(self, a):
        return ("P2", a[:-1]) if a and a[-1].lower() == "p2" else ("P1", a)

    def do_friend(self, a):
        pass   # handled before the launch

    def do_host(self, a):
        if not self.hosting:
            self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
            self.hosting = True
            if self.friend:
                self.join("P2")
                self.wait_session("both in", COPIES, 10)
            self.call("P1", "lobby-close")

    def do_fusions(self, a):
        self.do_host([])
        self.call("P1", "lobby-open")
        self.call("P1", "lobby-set", allFusions="1" if a[0] == "on" else "0")
        self.call("P1", "lobby-close")

    def do_settings(self, a):
        c, _ = self.who(a)
        self.call(c, "click", path="Canvas/MainMenu(Clone)/Grave/OptionButton")
        time.sleep(1.5)

    def do_lobby(self, a):
        c, _ = self.who(a)
        self.call(c, "lobby-open")
        time.sleep(1.0)

    def do_level(self, a):
        if self.friend:
            self.do_host([])
        kind = 1 if len(a) > 1 and a[1] == "challenge" else 0
        self.call("P1", "enter-level", type=kind, number=int(a[0]), timeout_s=60)
        if self.friend:
            self.wait_level("P2 in the level", "P2", lambda v: v.get("onCardScreen") or v.get("gameStatus") == "InGame", 60)
        time.sleep(1.0)

    def do_pick(self, a):
        c, a = self.who(a)
        say(f"      {self.call(c, 'pick', plant=int(a[0]), extra=len(a) > 1 and a[1] == 'extra')}")
        time.sleep(0.4)

    def do_start(self, a):
        if self.level("P1").get("gameStatus") == "InGame":
            return
        if self.friend:
            self.call("P2", "start")
            time.sleep(0.6)
        self.call("P1", "start")
        self.wait_level("the level runs", "P1", lambda v: v.get("gameStatus") == "InGame", 30)
        if self.friend:
            self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn"), 30)
        time.sleep(1.0)

    def do_sun(self, a):
        self.call("P1", "set-sun", sun=int(a[0]))

    def do_plant(self, a):
        say(f"      {self.call('P1', 'plant', type=int(a[0]), row=int(a[1]), col=int(a[2]))}")

    def do_zombie(self, a):
        say(f"      {self.call('P1', 'mirror-test-spawn', kind='zombie', type=int(a[0]), row=int(a[1]))}")

    def do_speed(self, a):
        self.call("P1", "timescale", value=float(a[0]))

    def do_wait(self, a):
        time.sleep(float(a[0]))

    def do_click(self, a):
        c, a = self.who(a)
        self.call(c, "fake-click", x=number(a[0]), y=number(a[1]))
        time.sleep(0.8)

    def do_card(self, a):
        c, a = self.who(a)
        k = self.card(c, int(a[0]))
        self.do_click([str(float(k["x"])), str(float(k["y"]))] + ([c.lower()] if c == "P2" else []))

    def do_cell(self, a):
        c, a = self.who(a)
        self.do_click([str(float(play.COL_X(int(a[1])))), str(float(play.ROW_Y(int(a[0]))))] + ([c.lower()] if c == "P2" else []))

    def do_point(self, a):
        c, a = self.who(a)
        self.call(c, "point", x=number(a[0]), y=number(a[1]))
        time.sleep(0.5)

    def do_shot(self, a):
        self.shots_taken += 1
        name = a[0] if a else f"shot{self.shots_taken}"
        if self.friend:
            self.shots(name)
        else:
            self.call("P1", "screenshot", path=os.path.join(self.out, name + ".png"))
        time.sleep(0.5)

    def do_bot(self, a):
        c = "P1"
        if a[0].lower() in ("p1", "p2"):
            c, a = a[0].upper(), a[1:]
        kw = {}
        for w in a[1:]:
            k, v = w.split("=", 1)
            try:
                kw[k] = number(v)
            except ValueError:
                kw[k] = v
        say("      " + json.dumps(self.call(c, a[0], **kw), ensure_ascii=False))

    def run(self, steps):
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES), "-AllowOthers")
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        for words in steps:
            say("> " + " ".join(words))
            getattr(self, "do_" + words[0].lower())(words[1:])
        self.assert_isolated(COPIES)


def main(argv):
    if not argv or argv[0] in ("-h", "--help"):
        print(__doc__)
        return 2
    if argv[0] == "-c":
        text = argv[1]
    else:
        with open(argv[0], encoding="utf-8") as f:
            text = f.read()
    steps = parse(text)
    unknown = [w[0] for w in steps if not hasattr(Sim, "do_" + w[0].lower())]
    if unknown or not steps:
        print("unknown command(s): " + ", ".join(unknown) if unknown else "nothing to do")
        return 2
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    Sim.friend = any(w[0].lower() == "friend" for w in steps) or any(w[-1].lower() == "p2" for w in steps)
    if not Sim.friend:
        COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "sim-runs", datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say("REFUSED: the registry dirty flag exists.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure("owner-save snapshot failed; nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Sim(out_dir).run(steps)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say(f"SIM {'DONE' if finished and clean else 'FAILED'}; pictures in {out_dir}")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
