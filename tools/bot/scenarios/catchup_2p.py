"""Catch up or borrow, in two copies (plan Task 7). Both test saves are put back afterwards.

  py -I tools/bot/scenarios/catchup_2p.py main|recover
"""
import json, os, shutil, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, os.path.join(TOOLS, "dev"))
sys.path.insert(0, os.path.join(TOOLS, "probe"))
import sim  # noqa: E402
from probe_progress import diff, brief  # noqa: E402

base, say, check, until, Failure = sim.base, sim.say, sim.base.check, sim.base.until, sim.base.Failure
lvl = sim.lvl
ROOT = os.environ.get("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF_MP")
KEEP = ROOT + r"\catchup-keep"


def save(c):
    return ROOT + rf"\{c}\UserData\FusionMP\TestSave\playerData.json"


def data(c):
    with open(save(c), encoding="utf-8-sig") as f:
        return json.load(f)


def raw(c):
    with open(save(c), "rb") as f:
        return f.read()


def make_behind(c):
    """The friend's test save early in round 1 (levels 1-2 done): behind the host, whatever earlier runs left in it. The run
    puts the original back at the end (KEEP)."""
    d = data(c)
    n = len(d.get("advLevelCompleted") or [])
    d["advLevelCompleted"] = [i in (1, 2) for i in range(max(n, 50))]
    d["advLevel"], d["advZhouMu"] = 3, 1
    os.chmod(save(c), 0o666)
    with open(save(c), "w", encoding="utf-8") as f:
        json.dump(d, f)


class Catch(sim.Sim):
    phase = "main"

    def progress(self, c):
        return self.call(c, "progress")

    def ask(self, **kw):
        return self.call("P2", "catchup", **kw)

    def host_session(self):
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)

    def join_friend(self):
        self.join("P2")
        self.wait_session("both in", ["P1", "P2"], 15)
        self.call("P2", "lobby-open")

    def leave_friend(self):
        self.call("P2", "leave")
        time.sleep(2)

    def asked(self, label):
        until(label, 10, lambda: (None if self.ask()["asking"] else "no question", None))

    def not_asked(self, label):
        time.sleep(4)
        check(not self.ask()["asking"], label)

    def run(self, _):
        copies = ["P1", "P2"] if self.phase in ("main", "profile") else ["P2"]
        sim.COPIES[:] = copies
        for c in copies:   # a one-copy phase: the scenario was built before COPIES shrank
            self.bots.setdefault(c, base.Bot(c))
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(copies), "-AllowOthers", "-MinFreeGB", os.environ.get("FUSIONMP_MIN_FREE_GB", "13"))
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch refused (exit {code})")
        self.setup()
        getattr(self, self.phase)()
        self.assert_isolated(["P1"] if self.phase == "main" else copies)   # main ends by killing P2 on purpose; recover checks it

    def recover(self):
        check(raw("P2") == open(KEEP + r"\P2-start.json", "rb").read(), "after the kill, the next start has the old save back")
        say(f"      {brief(self.progress('P2'))}")
        # The run is over: the friend's test save as it was before the first phase (other scenarios need its progress).


    def files(self):
        d = ROOT + r"\P2\UserData\FusionMP\TestSave"
        return d + r"\playerData.json", d + r"\Saves\probe\playerData.json"

    def newest_backup(self):
        b = ROOT + r"\P2\UserData\FusionMP\catch-up-backups"
        return os.path.join(b, sorted(os.listdir(b))[-1], "playerData.json")

    def profile(self):
        root, prof = self.files()
        os.makedirs(os.path.dirname(prof), exist_ok=True)
        shutil.copy2(root, prof)
        read = lambda p: open(p, "rb").read()
        root0, prof0 = read(root), read(prof)
        say(f"      friend save folder {self.call('P2', 'profile', name='probe')['path']}")
        self.call("P2", "progress-load")
        self.call("P1", "progress-set", current=24, done=",".join(map(str, range(1, 24))))
        self.call("P1", "lobby-set", friendsOwn=1)
        self.host_session()
        self.join_friend()
        self.asked("profile: asked")
        self.ask(answer=1)
        say(f"      profile catch up: {self.ask()}")
        after = json.loads(read(prof).decode("utf-8-sig"))
        changed = [d.split(":")[0] for d in diff(json.loads(prof0.decode("utf-8-sig")), after)]
        check(changed == ["advLevel", "advLevelCompleted"], f"profile: only the two values changed in the profile file: {changed}")
        check(read(root) == root0, "profile: the other save is untouched")
        check(read(self.newest_backup()) == prof0, "profile: the backup is the old profile save")

        # Read-only save file.
        self.leave_friend()
        with open(prof, "wb") as f:
            f.write(prof0)
        before = self.call("P2", "progress-load")
        os.chmod(prof, 0o444)
        try:
            self.join_friend()
            self.asked("read-only: asked")
            self.ask(answer=1)
            r = self.ask()
            say(f"      read-only: {r}")
            now = self.progress("P2")
            check(read(prof) == prof0, "read-only: the file is unchanged")
            check(now["current"] == before["current"] and now["done"] == before["done"], f"read-only: memory unchanged ({brief(now)})")
            check(r["standing"] == "Borrowing" and "Please close the game" not in r["line"], "read-only: borrowing, saving not blocked")
        finally:
            os.chmod(prof, 0o666)

        # Killed mid-save on a profile: the next start restores that profile's file.
        self.leave_friend()
        self.join_friend()
        self.asked("kill: asked")
        self.soft("answer then die", lambda: self.ask(answer=1, fail=1, die=1))
        time.sleep(5)
        check(read(prof) != prof0, "kill: the profile save is left broken")
        shutil.copy2(root, KEEP + r"\root.json")
        with open(KEEP + r"\profile.json", "wb") as f:
            f.write(prof0)

    def profile_recover(self):
        root, prof = self.files()
        check(open(prof, "rb").read() == open(KEEP + r"\profile.json", "rb").read(), "profile: the next start restored the profile save")
        check(open(root, "rb").read() == open(KEEP + r"\root.json", "rb").read(), "profile: the other save is still untouched")

    def main(self):
        make_behind("P2")
        self.call("P2", "progress-load")
        start = raw("P2")
        say(f"      friend {brief(self.progress('P2'))}")
        q = self.call("P1", "progress-set", current=24, done=",".join(map(str, range(1, 24))))
        say(f"      host {brief(q)}")
        self.call("P1", "lobby-set", friendsOwn=0)
        self.host_session()
        self.join_friend()
        self.not_asked("option off: no question")

        self.call("P1", "lobby-set", friendsOwn=1)
        self.asked("option on, friend behind: asked")
        self.call("P2", "screenshot", path=os.path.join(self.out, "question.png"))
        time.sleep(1)
        r = self.ask(answer=0)
        r = self.ask()
        say(f"      borrow: {r}")
        check(raw("P2") == start and r["standing"] == "Borrowing", "just borrow: save unchanged, borrowing")
        self.call("P1", "lobby-close")
        self.call("P2", "lobby-close")
        self.call("P1", "enter-level", type=0, number=24, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen"), 60)
        time.sleep(2)
        self.call("P2", "screenshot", path=os.path.join(self.out, "borrowed-cards.png"))
        time.sleep(1)
        check(raw("P2") == start, "in the level: save still unchanged")
        self.call("P1", "to-menu")
        time.sleep(6)

        self.leave_friend()
        self.join_friend()
        self.asked("a new session asks again")
        self.ask(answer=1, fail=1)
        r = self.ask()
        say(f"      injected failure: {r['line']}")
        p = self.progress("P2")
        check(raw("P2") == start and p["current"] == json.loads(start.decode('utf-8-sig'))["advLevel"], "failed check: old file and old memory back")

        self.leave_friend()
        self.join_friend()
        self.asked("asked again")
        before = data("P2")
        self.ask(answer=1)
        r = self.ask()
        say(f"      catch up: {r}")
        after = data("P2")
        changed = [d.split(":")[0] for d in diff(before, after)]
        check(changed == ["advLevel", "advLevelCompleted"], f"only the two progress values changed: {changed}")
        p = self.progress("P2")
        say(f"      friend now {brief(p)}")
        check(p["current"] == 24 and r["standing"] == "CaughtUp", "caught up to level 24")
        backups = ROOT + r"\P2\UserData\FusionMP\catch-up-backups"
        newest = sorted(os.listdir(backups))[-1]
        check(open(os.path.join(backups, newest, "playerData.json"), "rb").read() == start, "the backup is the old save")

        self.leave_friend()
        self.join_friend()
        self.not_asked("no longer behind: no question")

        # The friend ahead: the host back on its own (lower) save.
        self.leave_friend()
        self.call("P1", "progress-load")
        say(f"      host reloaded {brief(self.progress('P1'))}")
        ahead = raw("P2")
        self.join_friend()
        self.not_asked("friend ahead: no question")
        check(raw("P2") == ahead, "friend ahead: save unchanged")

        # Killed between the save and the check: the next start puts the old file back.
        self.leave_friend()
        with open(save("P2"), "wb") as f:
            f.write(start)
        with open(KEEP + r"\P2-start.json", "wb") as f:   # what the next start must put back (recover)
            f.write(start)
        self.call("P2", "progress-load")
        self.call("P1", "progress-set", current=24, done=",".join(map(str, range(1, 24))))
        self.join_friend()
        self.asked("asked before the kill")
        self.soft("answer then die", lambda: self.ask(answer=1, fail=1, die=1))
        time.sleep(5)
        check(raw("P2") != start, "the copy died leaving a broken save")


if __name__ == "__main__":
    if os.path.exists(base.DIRTY_FLAG):
        sys.exit("REFUSED: dirty flag")
    Catch.phase = sys.argv[1]
    two = Catch.phase in ("main", "profile")
    sim.COPIES[:] = ["P1", "P2"] if two else ["P2"]
    sim.Sim = Catch
    sim.Catch = Catch
    Catch.friend = two
    # main plants a broken save (fail=1): the game must log that the catch-up failed and put the save back
    base.EXPECTED_ERRORS.append("catch-up: failed, putting the save back")
    os.makedirs(KEEP, exist_ok=True)
    # Each copy's save before any phase changed it, kept once (a run that died must not make a changed save the baseline).
    for c in ("P1", "P2"):
        base_file = KEEP + rf"\{c}-baseline.json"
        if two and not os.path.exists(base_file):
            shutil.copy2(save(c), base_file)
    if two:
        for c in ("P1", "P2"):
            shutil.copy2(save(c), KEEP + rf"\{c}.json")
    code = sim.main(["-c", "friend; wait 0" if two else "wait 0"])
    if Catch.phase == "recover":   # the last phase: both saves back to the baseline, after the copies are closed
        for c in ("P1", "P2"):
            base_file = KEEP + rf"\{c}-baseline.json"
            if os.path.exists(base_file):
                shutil.copy2(base_file, save(c))
                os.remove(base_file)
        print("catch-up: test saves put back to their baseline")
    sys.exit(code)
