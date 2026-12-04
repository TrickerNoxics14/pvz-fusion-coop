"""Milestone 3a run: P1 hosts and plays level 2, P2 watches it mirrored live.

  py -I tools/bot/scenarios/mirror_2p.py [--min-free-gb N] [--out-dir DIR] [--dry-run] [--allow-others]

Passes only when, for 3 minutes of play, P2's lawn holds only what P1 sends (per kind never more than P1 had a moment
ago), no sync mismatch is reported on either side, every host entity was made on P2, and after the level P2's lawn is
empty and it is back in the lobby. Cleanup (kill, log merge, owner save compare) always runs.
"""
import argparse
import datetime
import json
import os
import signal
import sys
import time
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import scenario_util as util  # noqa: E402
import level_2p as lvl  # noqa: E402

base = lvl.base
COPIES = lvl.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
KINDS = ["plants", "zombies", "bullets", "suns", "money", "mowers", "gridItems"]
# (type, row, col): a Sunflower and two Peashooters per row. Four plants lost level 2 at 93 s in probe run 2; with these
# 15 the host wins it in about a minute (run B), and the check covers the whole level to the trophy.
PLANTS = [(1, r, 0) for r in range(5)] + [(0, r, c) for r in range(5) for c in (1, 2)]

STEPS = {
    1: "snapshot the owner save, launch P1 and P2, names, lobbies",
    2: "P1 hosts, P2 joins; P1 enters level 2; P2 readies; P1 starts",
    3: "P1 plants 15 plants by bot; P2 shows them",
    4: "the whole level until P1 wins (at most 3 minutes): P2 creates nothing by itself, never has more plants/zombies/mowers/graves than P1 had, "
       "zero sync mismatches, nothing failed to build, the same progress bar and zombie counter, P2 shows the trophy; screenshots every 20 s",
    5: "P1 returns to the menu: P2's lawn is empty and P2 is back in the lobby",
}
base.STEPS = STEPS


def counts(lawn):
    return {k: len(lawn.get(k) or []) for k in KINDS}


CREATES = ("CreatePlant.SetPlant", "CreateZombie.SetZombie", "CreateZombie.SetZombieWithMindControl", "CreateBullet.SetBullet",
           "CreateItem.SetCoin", "CreateMower.SetMower", "GridItem.SetGridItem", "Lawnf.SetAward")


def living(lawn):
    """Zombies still on the lawn as entities. The host's dying ones (status Dying, health 0) play their death animation
    after the mirror has removed them (death animations are milestone 4; run 2 of the arm/head set)."""
    return [z for z in lawn.get("zombies") or [] if z.get("status") != "Dying" and (z.get("health") or 0) > 0]


def armor_worn(lawn):
    """Sorted (zombie type, row, armor stage) of every living zombie that still wears its first armor, as the player sees it."""
    return sorted((z.get("type"), z.get("row"), z.get("armor1Stage")) for z in living(lawn) if z.get("armor1Obj"))


def body_lost(lawn):
    """Sorted (zombie type, row, arm lost, head lost) of every living zombie: what the player sees of its body."""
    return sorted((z.get("type"), z.get("row"), bool(z.get("armLost")), bool(z.get("headLost"))) for z in living(lawn))


def own_creates(lawn):
    """Create-function calls on this copy that the friend mirror did not make (probe hook counts minus the mirror's)."""
    calls = lawn.get("calls") or {}
    # "@top": outside calls only, so a create that calls another create inside (fusion) counts once, like the mirror's.
    return sum(int(calls.get(n + "@top", 0)) for n in CREATES) - int(lawn.get("mirrorCreateCalls", 0))


class Scenario(lvl.Scenario):
    def step(self, n):   # level_2p's step() reads its own STEPS
        say()
        say(f"--- step {n}: {base.STEPS[n]}")
        self.mark(f"step {n}: {base.STEPS[n]}")

    def run(self, min_free_gb, allow_others=False):
        say(); say(f"--- step 1: {STEPS[1]}")
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.bots["P1"].call("host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.bots["P1"].call("lobby-close")
        self.bots["P1"].call("enter-level", type=0, number=2, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda lv: lv.get("onCardScreen") and lv.get("phase") == "Picking", 60)
        self.bots["P2"].call("start")
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 5)
        self.bots["P1"].call("start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 15)
        self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 20)

        self.step(3)
        for t, r, c in PLANTS:
            got = self.bots["P1"].call("plant", type=t, row=r, col=c)
            check(got.get("made"), f"P1 planted type {t} at row {r} col {c} ({got.get('made')})")
        until("P2 shows P1's plants", 3,
              lambda: (None if counts(self.bots["P2"].call("lawn"))["plants"] >= len(PLANTS) else "not yet", None))
        self.shots("planted")

        self.step(4)
        start = time.monotonic()
        prev_p1 = counts(self.bots["P1"].call("lawn"))
        lawn0 = self.bots["P2"].call("lawn")
        own0 = own_creates(lawn0)
        die0 = int((lawn0.get("calls") or {}).get("Zombie.Die", 0))
        say(f"      P2's own create calls before the check (its level start): {own0}")
        shots_at = {s: f"{s:03d}s" for s in range(20, 181, 20)}   # the owner asked for many screenshots
        worst = {k: 0 for k in KINDS}
        won = False
        armor_broke = False
        body_seen = False
        texts_seen = 0
        hud_off = {"progressShown": 0, "zombieCountShown": 0, "armorWorn": 0, "bodyLost": 0}   # consecutive samples where P2's HUD differs from P1's
        while time.monotonic() - start < 180:
            time.sleep(2)
            lawn2 = self.bots["P2"].call("lawn")
            lawn1 = self.bots["P1"].call("lawn")
            p2 = counts(lawn2)
            p1 = counts(lawn1)
            with open(os.path.join(self.out, "last-lawns.json"), "w", encoding="utf-8") as f:   # evidence if a check below fails
                json.dump({"t": round(time.monotonic() - start, 1), "P1": lawn1, "P2": lawn2}, f, indent=1, default=str)
            # The HUD the game draws from the board: progress bar and zombie counter follow the host's (run 2 screenshots).
            # Armor the player sees: zombies wearing their cone/bucket, and their crack stages (run 2a: a cone stayed on).
            lawn1["armorWorn"], lawn2["armorWorn"] = armor_worn(lawn1), armor_worn(lawn2)
            lawn1["bodyLost"], lawn2["bodyLost"] = body_lost(lawn1), body_lost(lawn2)
            # A friend never runs a zombie's own Die, and nothing a damage visual tried to make got through (exact).
            die2 = int((lawn2.get("calls") or {}).get("Zombie.Die", 0))
            check(die2 == die0, f"P2 never ran Zombie.Die ({die0} at the start, {die2} now)") if die2 != die0 else None
            check(int(lawn2.get("createsSkipped", 0)) == 0, f"no damage visual on P2 tried to create anything ({lawn2.get('createsSkipped')} skipped)") if lawn2.get("createsSkipped") else None
            body_seen = body_seen or int(lawn2.get("bodyCalls", 0)) > 0
            # Armor and body: 3 samples (6 s). P2 runs ~100 ms behind, and a pea landing between the P2 and P1 samples can put a
            # zombie on either side of the arm or head threshold twice in a row (final set run 3: 90 vs 70, threshold 90).
            for key, limit in (("progressShown", 2), ("zombieCountShown", 3), ("armorWorn", 3), ("bodyLost", 3)):
                hud_off[key] = hud_off[key] + 1 if lawn1.get(key) != lawn2.get(key) else 0
                check(hud_off[key] < limit, f"P2's {key} follows P1's (P1 {lawn1.get(key)!r}, P2 {lawn2.get(key)!r}, {hud_off[key]} samples in a row)") if hud_off[key] >= limit else None
            armor_broke = armor_broke or int(lawn2.get("armorCalls", 0)) > 0
            host_texts = int(lawn1.get("hostWaveTexts", 0))
            if host_texts > texts_seen:
                # The host just showed a wave text ("huge wave", "final wave"): picture both while it is on screen.
                texts_seen = host_texts
                say(f"      P1 shows wave text #{host_texts} ({lawn1.get('waveTextsOnBoard')}); P2 board: {lawn2.get('waveTextsOnBoard')}")
                self.shots(f"wave-text-{host_texts}")
            if lawn1.get("prizes"):
                # The host won: the trophy is on its lawn (the game's status stays InGame until it is clicked).
                say(f"      P1 won at {time.monotonic() - start:.0f} s: trophy {lawn1['prizes'][0]}")
                got, _ = until("P2 shows the trophy", 3, lambda: ((None if self.bots["P2"].call("lawn").get("prizes") else "no trophy on P2"), None))
                self.shots("won")
                won = True
                break
            # Exact: every create call on P2 is one of the mirror's (read in one frame on P2).
            own = own_creates(lawn2)
            check(own == own0, f"P2 creates nothing by itself (create calls not made by the mirror: {own0} at the start, {own} now)") if own != own0 else None
            for k in KINDS:
                worst[k] = max(worst[k], p1[k])
                if k in ("bullets", "suns", "money"):
                    continue   # peas and suns live a second or two (suns are collected at once); two samples taken at different moments differ (runs 1, 2). The exact check above covers them.
                allowed = max(p1[k], prev_p1[k])    # P2 runs about 100 ms behind
                check(p2[k] <= allowed, f"P2 has no {k} of its own ({p2[k]} on P2, P1 had {prev_p1[k]} then {p1[k]})") if p2[k] > allowed else None
            prev_p1 = p1
            m2 = (self.level("P2").get("mirror") or {})
            m1 = (self.level("P1").get("mirror") or {})
            check(m2.get("mismatchesSent", 0) == 0 and m1.get("hostMismatches", 0) == 0,
                  f"no sync mismatch ({m2.get('mismatchesSent')} reported by P2, {m1.get('hostMismatches')} on P1)") if (m2.get("mismatchesSent") or m1.get("hostMismatches")) else None
            check(m2.get("failedCreates", 0) == 0, f"every entity built on P2 (failed {m2.get('failedCreates')})") if m2.get("failedCreates") else None
            el = time.monotonic() - start
            for s in list(shots_at):
                if el >= s:
                    self.shots(shots_at.pop(s))
            if self.level("P1").get("gameStatus") != "InGame":
                say("      P1's level ended early (won or lost); the check stops here")
                break
        say(f"      most entities on P1 at once: {worst}")
        check(worst["zombies"] > 0, "zombies appeared during the run (the check saw a real level)")
        check(won, "P1 won level 2 and P2 showed the trophy (the whole level, start to win, was mirrored)")
        check(armor_broke, "P2 showed armor damage at least once (level 2 has Coneheads)")
        check(body_seen, "P2 showed body damage at least once (arms and heads)")
        end1, end2 = self.bots["P1"].call("lawn"), self.bots["P2"].call("lawn")
        h_t, f_t = int(end1.get("hostWaveTexts", 0)), int(end2.get("friendWaveTexts", 0))
        check(h_t > 0, f"P1 showed at least one wave text (level 2 has a final wave; {h_t})")
        check(f_t == h_t, f"P2 showed every wave text P1 showed (P1 {h_t}, P2 {f_t})")
        shown = int(end2.get("visualsShown", 0))
        check(shown > 100, f"P2 replayed the host's visuals: animation triggers, hit flashes, splats, numbers ({shown})")
        say("  ok: the whole level with zero mismatches, nothing extra on P2, the same HUD and the trophy")

        self.step(5)
        self.to_menu_both()
        lawn2 = self.bots["P2"].call("lawn")
        p2 = counts(lawn2)
        p2["prizes"] = len(lawn2.get("prizes") or [])
        check(sum(p2.values()) == 0, f"P2's lawn is empty after the level ({p2})")
        until("P2 is back in its lobby", 10,
              lambda: (None if util.lobby_status(self.bots["P2"].status()) == "The level is over." else "not yet", None))
        self.assert_isolated(COPIES)
        self.mark("scenario checks passed")
        time.sleep(0.5)


def main(argv=None):
    ap = argparse.ArgumentParser(description="Milestone 3a mirror scenario (2 real copies).")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "mirror-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if args.dry_run:
        for n, t in STEPS.items():
            say(f"  step {n}: {t}")
        return 0
    if os.path.exists(base.DIRTY_FLAG):
        say(f"REFUSED: {base.DIRTY_FLAG} exists; run launch.ps1 -Kill and owner-save.ps1 -Compare first.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    passed, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            logs_before = util.snapshot_logs(base.ROOT, COPIES)
            Scenario(out_dir).run(args.min_free_gb, args.allow_others)
            passed = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:  # noqa: BLE001
            say(f"FAIL: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SCENARIO OK" if passed and clean else "SCENARIO FAILED")
    return 0 if passed and clean else 1


if __name__ == "__main__":
    sys.exit(main())
