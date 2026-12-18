"""One player (P1) wins tower defense level N alone with the game's own win, and the save files before and after are diffed.
Shows what a tower win changes in the save (the reward a friend must also get). Test copy only.

  py -I tools/bot/tower_solo_save.py [--level 1] [--allow-others]
"""
import argparse, json, os, shutil, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import fmp  # noqa: E402

ROOT = os.environ.get("FUSIONMP_TEST_ROOT", r"C:\Games\PvZF42")
SAVE = os.path.join(ROOT, "P1", "UserData", "FusionMP", "TestSave")
SNAP_BEFORE = os.path.join(ROOT, "tower-save-before")
SNAP_AFTER = os.path.join(ROOT, "tower-save-after")


def snap(dst):
    if os.path.isdir(dst):
        shutil.rmtree(dst)
    shutil.copytree(SAVE, dst)


def flat(d, prefix=""):
    out = {}
    if not os.path.isdir(d):
        return out
    for dp, _, fs in os.walk(d):
        for f in fs:
            p = os.path.join(dp, f)
            rel = os.path.relpath(p, d)
            try:
                out[rel] = open(p, "rb").read()
            except OSError:
                out[rel] = b"?"
    return out


def wait(what, secs, pred):
    end = time.time() + secs
    last = None
    while time.time() < end:
        try:
            last = pred()
            if last:
                return last
        except Exception as e:  # noqa: BLE001
            last = str(e)
        time.sleep(0.8)
    raise TimeoutError(f"{what}: {last}")


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--level", type=int, default=1)
    ap.add_argument("--allow-others", action="store_true")
    a = ap.parse_args(argv)
    env = dict(os.environ, FUSIONMP_TEST_ROOT=ROOT, FUSIONMP_NOPROBE="1")
    os.environ.update(env)
    args = ["-Copies", "P1", "-MinFreeGB", "6"] + (["-AllowOthers"] if a.allow_others else [])
    out = subprocess.run(["pwsh", "-NoProfile", "-File", os.path.join(HERE, "..", "launch.ps1"), *args],
                         capture_output=True, text=True, env=env)
    print("launch exit", out.returncode, out.stdout[-300:])
    if out.returncode != 0:
        return 1
    c = fmp.Copy("P1")
    try:
        st = wait("P1 ready", 180, lambda: (lambda s: s if s.get("menuEntryInstalled") and s.get("isolation", {}).get("applied") else None)(c.call("status")))
        for _ in range(10):
            try:
                c.call("click", path="CanvasUp/NoticePauseMenu(Clone)/Image"); time.sleep(0.8)
            except Exception:  # noqa: BLE001
                break
        c.call("setname", name="Alice")
        print("progress before:", c.call("progress"))
        snap(SNAP_BEFORE)
        subprocess.run(['reg.exe', 'export', r'HKCU\Software\LanPiaoPiao\PlantsVsZombiesRH', os.path.join(ROOT, 'tower-reg-before.reg'), '/y'], capture_output=True)
        c.call("enter-level", type=9, number=a.level, timeout_s=60)
        wait("card screen", 60, lambda: c.call("level").get("onCardScreen") or None)
        time.sleep(1.5)
        for t in (c.call("level").get("library") or [350, 351])[:2]:
            try:
                c.call("pick", plant=t, extra=False)
            except Exception as e:  # noqa: BLE001
                print("pick", t, e)
        c.call("start")
        wait("in game", 60, lambda: c.call("level").get("gameStatus") == "InGame" or None)
        time.sleep(3)
        print("winning with the game's own win")
        print(c.call("force-win"))
        time.sleep(6)
        # Let the trophy show; list what is on the screen so the prize click can be found.
        print("prize click:", c.call("prize-click"))
        time.sleep(5)
        print("state after prize:", c.call("status").get("state"), c.call("status").get("scene"))
    finally:
        try:
            print('to menu:', c.call('to-menu', timeout_s=60) if False else c.call('to-menu'))
        except Exception as e:  # noqa: BLE001
            print('to-menu:', str(e)[:200])
        time.sleep(4)
        try:
            print("progress after:", c.call("progress"))
        except Exception as e:  # noqa: BLE001
            print("progress after failed:", str(e)[:150])
        subprocess.run(['reg.exe', 'export', r'HKCU\Software\LanPiaoPiao\PlantsVsZombiesRH', os.path.join(ROOT, 'tower-reg-after.reg'), '/y'], capture_output=True)
        snap(SNAP_AFTER)
        b, a2 = flat(SNAP_BEFORE), flat(SNAP_AFTER)
        changed = sorted(k for k in set(b) | set(a2) if b.get(k) != a2.get(k))
        print("CHANGED FILES:", changed)
        for k in changed:
            if k.lower().endswith(".json") and k in b and k in a2:
                try:
                    jb, ja = json.loads(b[k]), json.loads(a2[k])
                    diff = {x: (jb.get(x), ja.get(x)) for x in set(jb) | set(ja) if jb.get(x) != ja.get(x)}
                    print("JSON", k, json.dumps(diff, ensure_ascii=False)[:2500])
                except Exception as e:  # noqa: BLE001
                    print("json", k, e)
        subprocess.run(["pwsh", "-NoProfile", "-File", os.path.join(HERE, "..", "launch.ps1"), "-Kill"], env=env)
    return 0


if __name__ == "__main__":
    sys.exit(main())
