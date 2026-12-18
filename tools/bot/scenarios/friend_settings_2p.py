"""A friend's settings and loadouts changed during a session are kept (co-op menus, goal 7). Both test saves are put back afterwards.

  py -I tools/bot/scenarios/friend_settings_2p.py main

Two copies: P1 host, P2 friend. Visible windows only (never FUSIONMP_OFFSCREEN).
"""
import json, os, shutil, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, os.path.join(TOOLS, "dev"))
sys.path.insert(0, os.path.join(TOOLS, "probe"))
import sim  # noqa: E402

base, say, check, until, Failure = sim.base, sim.say, sim.base.check, sim.base.until, sim.base.Failure
lvl = sim.lvl
ROOT = os.environ.get("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF_MP")
KEEP = ROOT + r"\friend-settings-keep"
NOT_SAVED = "Your settings could not be saved yet. Close this game only after leaving the session."
# The only config keys a flush may change.
MAY_DIFFER = {"gameMusicVolume", "gameSoundVolume", "damagePop", "savedCardGroups"}


def save(c):
    return ROOT + rf"\{c}\UserData\FusionMP\TestSave\playerData.json"


def data(c):
    with open(save(c), encoding="utf-8-sig") as f:
        return json.load(f)


def raw(c):
    with open(save(c), "rb") as f:
        return f.read()


def put(c, blob):
    os.chmod(save(c), 0o666)
    with open(save(c), "wb") as f:
        f.write(blob)


def behind(blob):
    """The same save with the friend early in round 1 (levels 1-2 done): a friend the host can catch up."""
    d = json.loads(blob.decode("utf-8-sig"))
    n = len(d.get("advLevelCompleted") or [])
    d["advLevelCompleted"] = [i in (1, 2) for i in range(max(n, 50))]
    d["advLevel"], d["advZhouMu"] = 3, 1
    return json.dumps(d).encode("utf-8")


def diff_keys(a, b):
    """Top-level keys that differ, and config keys that differ (as 'config.x')."""
    out = []
    for k in sorted(set(a) | set(b)):
        if k == "config":
            continue
        if a.get(k) != b.get(k):
            out.append(k)
    ca, cb = a.get("config", {}), b.get("config", {})
    for k in sorted(set(ca) | set(cb)):
        if ca.get(k) != cb.get(k):
            out.append("config." + k)
    return out


class Friend(sim.Sim):
    def saved(self):
        return self.call("P2", "friend-saved")

    def ask(self, **kw):
        return self.call("P2", "catchup", **kw)

    def host_session(self):
        self.call("P1", "lobby-open")   # after a level the lobby is closed; hosting is done from it
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)

    def join_friend(self):
        self.join("P2")
        self.wait_session("both in", ["P1", "P2"], 15)
        self.call("P2", "lobby-open")

    def leave_friend(self):
        self.call("P2", "leave")
        time.sleep(2)

    def wait_flushed(self, label, secs=10):
        until(label, secs, lambda: (None if not self.saved()["dirty"] else "still pending", None))

    def run(self, _):
        sim.COPIES[:] = ["P1", "P2"]
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2", "-AllowOthers", "-MinFreeGB", os.environ.get("FUSIONMP_MIN_FREE_GB", "6"))
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch refused (exit {code})")
        self.setup()
        try:
            self.main()
        finally:
            for c in ("P1", "P2"):   # both test saves back, as they were
                try:
                    put(c, open(KEEP + rf"\{c}.json", "rb").read())
                except OSError as e:
                    say(f"      could not restore {c}: {e}")
        self.assert_isolated(["P1", "P2"])

    def main(self):
        start = raw("P2")
        before = data("P2")

        # 1. Changes in a session reach neither the file nor anything else.
        self.host_session()
        self.join_friend()
        self.call("P2", "friend-setting", key="music", value=0.10)
        self.call("P2", "friend-setting", key="sound", value=0.20)
        self.call("P2", "friend-setting", key="damagepop", value=0)
        self.call("P2", "friend-setting", key="gamespeed", value=2.0)   # the host-level effect: must never reach the file
        r = self.call("P2", "friend-loadout", op="save", name="Loadout42")
        s = self.saved()
        say(f"      in session: {s}")
        check(s["saveBlocks"] >= 5 and s["dirty"], "1: saves blocked and the changes noted")
        check(abs(s["music"] - before["config"]["gameMusicVolume"]) < 1e-6 and "Loadout42" not in s["loadouts"], "1: file still old")
        check(raw("P2") == start, "1: the save file is byte-identical during the session")

        # 2. A friend who follows a host level and leaves: nothing is written while the board is alive.
        self.call("P1", "lobby-close")
        self.call("P2", "lobby-close")
        self.call("P1", "enter-level", type=0, number=1, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen"), 60)
        time.sleep(2)
        check(raw("P2") == start, "2: board alive, file byte-identical (flush gate)")
        self.leave_friend()
        until("P2 at its menu", 20, lambda: (None if self.call("P2", "progress") is not None else "no", None))

        # 3. Back at the menu: written once, allow-listed keys only.
        self.wait_flushed("3: flushed within 10 s")
        s = self.saved()
        after = data("P2")
        say(f"      flushed: {s}")
        check(abs(s["music"] - 0.10) < 1e-6 and abs(s["sound"] - 0.20) < 1e-6 and s["damagePop"] is False, "3: music, sound, damage numbers kept")
        check("Loadout42" in s["loadouts"], "3: loadout kept")
        changed = diff_keys(before, after)
        say(f"      differs from the old save: {changed}")
        check(all(k.startswith("config.") and k[7:] in MAY_DIFFER for k in changed), f"3: only allow-listed keys differ: {changed}")
        check(s["gameSpeed"] == before["config"]["gameSpeed"] and s["difficulty"] == before["config"]["difficulty"], "3: gameSpeed and difficulty untouched")
        check(s["advLevel"] == before["advLevel"] and s["theMoneyCount"] == before["theMoneyCount"], "3: progress and money untouched")
        bk = ROOT + r"\P2\UserData\FusionMP\settings-backups"
        check(os.path.isdir(bk) and len(os.listdir(bk)) >= 1, "3: a backup of the old file was made")

        # 4. Deleting the last loadout is kept too. The host leaves its level first: a friend cannot join a level on its card screen.
        self.call("P1", "to-menu")
        time.sleep(3)
        self.join_friend()
        self.call("P2", "friend-loadout", op="delete", name="Loadout42")
        self.leave_friend()
        self.wait_flushed("4: flushed")
        s = self.saved()
        check("Loadout42" not in s["loadouts"] and abs(s["music"] - 0.10) < 1e-6, "4: loadout gone, settings unchanged")

        # 5. A settings-only change no longer blocks the catch-up. The friend starts behind the host (a save early in round 1).
        put("P2", behind(start))
        self.call("P2", "progress-load")
        self.host_session()
        self.call("P1", "progress-set", current=24, done=",".join(map(str, range(1, 24))))
        self.call("P1", "lobby-set", friendsOwn=1)
        self.join_friend()
        self.call("P2", "friend-setting", key="music", value=0.33)
        until("5: asked", 10, lambda: (lambda a: (None if a["asking"] else f"no question {a}", None))(self.ask()))
        self.ask(answer=1)
        r = self.ask()
        say(f"      catch up after a settings change: {r}")
        check("not saved yet" not in r["line"] and r["standing"] == "CaughtUp", "5: caught up, not refused")
        s = self.saved()
        check(abs(s["music"] - 0.33) < 1e-6 and not s["dirty"], "5: music kept on disk after the catch-up")
        self.call("P2", "screenshot", path=os.path.join(self.out, "lobby-notice.png"))
        self.leave_friend()

        # 6. Failure path: file not writable at the catch-up (again a friend behind the host).
        put("P2", behind(start))
        self.call("P2", "progress-load")
        self.join_friend()
        self.call("P2", "friend-setting", key="music", value=0.44)
        until("6: asked", 10, lambda: (None if self.ask()["asking"] else "no question", None))
        os.chmod(save("P2"), 0o444)
        onfile = raw("P2")
        self.ask(answer=1)
        r = self.ask()
        say(f"      read-only: {r}")
        check(r["line"] == NOT_SAVED, "6: the line says the settings could not be saved")
        s = self.saved()
        check(s["dirty"] and raw("P2") == onfile, "6: still pending, file byte-identical")
        self.call("P2", "screenshot", path=os.path.join(self.out, "settings-not-saved.png"))
        self.leave_friend()
        time.sleep(5)   # the retries meet a read-only file and must fail without harm
        check(raw("P2") == onfile and self.saved()["dirty"], "6: retries leave the file alone while it is read-only")
        os.chmod(save("P2"), 0o666)
        self.wait_flushed("6: the Frame flush succeeds after the file is writable")
        check(abs(self.saved()["music"] - 0.44) < 1e-6, "6: music on disk")

        # 6b. A newer value from a normal (unblocked) save wins over an older noted one.
        self.join_friend()
        self.call("P2", "friend-setting", key="music", value=0.55)
        self.call("P2", "lobby-close")
        os.chmod(save("P2"), 0o444)
        self.leave_friend()
        time.sleep(4)
        check(self.saved()["dirty"], "6b: held back by the read-only file")
        os.chmod(save("P2"), 0o666)
        self.call("P2", "friend-setting", key="music", value=0.70)   # outside a session: a normal save
        time.sleep(5)
        s = self.saved()
        check(abs(s["music"] - 0.70) < 1e-6 and not s["dirty"], "6b: the file ends with 0.7, not the older noted value")


if __name__ == "__main__":
    if os.path.exists(base.DIRTY_FLAG):
        sys.exit("REFUSED: dirty flag")
    sim.COPIES[:] = ["P1", "P2"]
    sim.Sim = Friend
    Friend.friend = True
    os.makedirs(KEEP, exist_ok=True)
    for c in ("P1", "P2"):
        shutil.copy2(save(c), KEEP + rf"\{c}.json")   # put back at the end of run()
    sys.exit(sim.main(["-c", "friend; wait 0"]))
