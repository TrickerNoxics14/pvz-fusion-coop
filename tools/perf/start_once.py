"""Start P1 alone (with whatever mods are in P1/Mods), wait for the main menu, print FusionMP's start-up PERF lines, stop it.

Extra NAME=VALUE arguments go into the environment, for example (start-up work 2026-12-08):
  py -I tools/perf/start_once.py FUSIONMP_PATCH_PROFILE=1           time each step of every game hook install
  py -I tools/perf/start_once.py FUSIONMP_PATCH_DUMP=C:/x/on.txt     write every hook in the game (compare two runs)
  py -I tools/perf/start_once.py FUSIONMP_NO_TYPE_CACHE=1           start without the delegate type cache
  py -I tools/perf/start_once.py SAVE_ML_LOG=C:/x/ml.log             keep MelonLoader's log of the run
Uses tools/launch.ps1, so every launch gate (memory, other games) applies."""
import os, sys, time, glob, subprocess
ROOT = r"C:\Games\PvZF42"; P1 = os.path.join(ROOT, "P1")
LAUNCH = r"C:\Games\PvZF42\repo\tools\launch.ps1"
def ps(*a, timeout=400):
    return subprocess.run(["pwsh", "-NoProfile", "-File", LAUNCH, *a], capture_output=True, text=True, timeout=timeout, env=os.environ)
def logs(): return set(glob.glob(os.path.join(P1, "UserData", "FusionMP", "logs", "*.log")))
extra = dict(a.split("=", 1) for a in sys.argv[1:])
os.environ.update({"FUSIONMP_TEST_ROOT": ROOT, "FUSIONMP_OFFSCREEN": "1", "FUSIONMP_NOPROBE": "1", **extra})
before = logs()
r = ps("-Copies", "P1")
if r.returncode != 0: print("launch failed", r.stdout[-600:]); ps("-Kill"); sys.exit(1)
t0 = time.time(); text = ""
while time.time() - t0 < 90:
    new = sorted(logs() - before, key=os.path.getmtime)
    text = "".join(open(f, encoding="utf-8", errors="replace").read() for f in new)
    if "scene Main" in text: break
    time.sleep(2)
t1 = time.time()
while "FUSIONMP_PATCH_DUMP" in extra and time.time() - t1 < 40:
    new = sorted(logs() - before, key=os.path.getmtime)
    if "patch dump" in "".join(open(f, encoding="utf-8", errors="replace").read() for f in new): break
    time.sleep(2)
time.sleep(6)
new = sorted(logs() - before, key=os.path.getmtime)
text = "".join(open(f, encoding="utf-8", errors="replace").read() for f in new)
keep = False
for l in text.splitlines():
    if " | " in l[:40] or l.startswith("~"):
        keep = any(k in l for k in ("after the game started", "start-up:", "patch profile", "hooks:", "hook timing", "patch dump", "delegate type"))
        if keep: print(l.split("| ")[-1][:300])
    elif keep: print("   " + l[:300])
ps("-Kill")
import shutil
if "SAVE_ML_LOG" in extra: shutil.copy(os.path.join(P1, "MelonLoader", "Latest.log"), extra["SAVE_ML_LOG"])
