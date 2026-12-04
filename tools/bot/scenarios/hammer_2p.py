"""Stage 3f: the hammer challenge together. P1 (host) enters it with P2 in the session; P2 comes in, hammers zombies with
its own clicks and plants a card.

  py -I tools/bot/scenarios/hammer_2p.py [--allow-others] [--min-free-gb N]
"""
import argparse
import datetime
import os
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
base.STEPS = {1: "launch", 2: "hammer level together", 3: "friend hammers", 4: "friend plants", 5: "leave"}
HAMMER_LEVEL = 123


class Ham(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}")

    def zombies(self, c):
        return [z for z in self.call(c, "lawn").get("zombies") or [] if z.get("status") != "Dying" and (z.get("health") or 0) > 0]

    def swing(self, c):
        """Picks up the hammer and clicks the zombie nearest the house. Returns that zombie as seen before the click."""
        zs = self.zombies(c)
        if not zs:
            return None
        b = self.call(c, "bank")
        self.click(c, b["hammerX"], b["hammerY"], wait=0.35)
        zs = self.zombies(c) or zs
        z = min(zs, key=lambda q: q.get("x", 99))
        self.click(c, z["x"] - 0.15, z["y"] + 1.8, wait=0.5)   # the hit box is above the position (probe: +1.2..+3.1)
        return z

    def hammer(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=1, number=HAMMER_LEVEL, timeout_s=60)
        self.wait_level("P2 in the level, mirroring", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 60)
        until("P1 runs", 10, lambda: (lambda w: (None if not w["for"] and w["timeScale"] > 0 else str(w), w))(self.call("P1", "waiting")))
        until("P2's bank has cards", 10, lambda: (None if [k for k in self.call("P2", "bank").get("cards") or [] if k] else "empty", None))
        key = lambda k: k["plantType"] if k["type"] == 0 and k.get("plantType", 0) > 0 else k["type"]
        cards1 = sorted(key(k) for k in self.call("P1", "bank").get("cards") or [] if k)
        cards2 = sorted(key(k) for k in self.call("P2", "bank").get("cards") or [] if k)
        check(cards1 == cards2 and len(cards2) >= 2, f"P2 has the level's cards too (P1 {cards1}, P2 {cards2})")
        banks = self.call("P1", "play").get("banks") or {}
        check("1" in banks and sorted(k["type"] for k in banks["1"]) == cards2, f"the host has one packet per card for P2 ({[k['type'] for k in banks.get('1') or []]})")
        say(f"      P2 cards: {[(key(k), k['cost'], k['active']) for k in self.call('P2', 'bank').get('cards') or [] if k]}")
        self.soft("shot", lambda: self.shots("start"))

        self.step(3)
        hits = swings = 0
        end = time.monotonic() + 60
        while time.monotonic() < end and hits < 2:
            before = {z.get("id", i): z for i, z in enumerate(self.zombies("P1"))}
            n0 = self.reply_count()
            z = self.swing("P2")
            if z is None:
                time.sleep(0.5)
                continue
            swings += 1
            until("P2's hammer reply", 5, lambda: (None if self.reply_count() > n0 else "none", None))
            time.sleep(0.6)
            after = self.zombies("P1")
            hp = lambda q: (q.get("health") or 0) + (q.get("armor1") or 0) + (q.get("armor2") or 0)
            hurt_list = []
            for q in before.values():   # each zombie on its own: matched by type, row height and nearby x (new ones keep arriving)
                same = [a for a in after if a.get("type") == q.get("type") and abs(a.get("y", 0) - q.get("y", 0)) < 0.3 and abs(a.get("x", 0) - q.get("x", 0)) < 1.2]
                if not same or min(hp(a) for a in same) < hp(q):
                    hurt_list.append((q.get("type"), hp(q), [hp(a) for a in same]))
            hurt = bool(hurt_list)
            say(f"      swing {swings}: zombies {len(before)}->{len(after)}, hurt or gone {hurt_list}")
            hits += 1 if hurt else 0
            if swings == 3:
                self.soft("shot", lambda: self.shots("hammering"))
            if self.level("P1").get("gameStatus") != "InGame":
                break
        say(f"      replies {self.play('P2').get('replies')}")
        check(hits >= 2, f"P2's swings hurt the host's zombies ({hits} of {swings})")

        self.step(4)
        self.call("P1", "set-sun", sun=1000)
        time.sleep(0.5)
        say(f"      P2 cards now: {[(k['type'], k['cost'], k['cd'], k['fullCd'], k['active']) for k in self.call('P2', 'bank').get('cards') or [] if k]}")
        usable = [k for k in self.call("P2", "bank").get("cards") or [] if k and k["active"]]
        check(len(usable) >= 2, f"two cards to plant ({len(usable)})")
        for col, k in enumerate(usable[:2], start=1):
            t = key(k)
            until(f"P2's card {t} ready", 60, lambda t=t: (None if (lambda c: c["cd"] >= c["fullCd"])(self.card("P2", t)) else "cooling", None))
            self.call("P1", "set-sun", sun=1000)
            time.sleep(0.3)
            sun0 = self.call("P1", "bank")["sun"]
            self.request(t, 2, col, "Ok")
            here = [p["type"] for p in self.play("P1").get("plants") or [] if p["row"] == 2 and p["col"] == col]
            check(here == [t], f"the host planted the card's own plant {t} ({here})")
            spent = sun0 - self.call("P1", "bank")["sun"]
            check(spent == k["cost"], f"it cost the card's price {k['cost']} (spent {spent})")
        self.soft("shot", lambda: self.shots("planted"))

        self.step(5)
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "hammer2p-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Ham(out_dir).hammer(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("HAMMER RUN PASSED" if finished and clean else "HAMMER RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
