"""Effect sync (owner 2026-12-09: "Doomstorm" = Doom-shroom + Blover, DoomBlover 1275; friends get every effect, lawn
sound and screen shake). Night level 11 together (mushrooms awake): zombies on the lawn, then P1 (host) fuses a DoomBlover
the way a player does (a Doom-shroom, then a Blover onto it; its splat, type 27, on every zombie each second goes through
ParticleManager.Spawn) and plants a plain Doom-shroom (its cloud, type 25, through Spawn, a screen shake, its sound). Each
step counts from its own start: P2 (friend) must show that step's own effect types, shakes and sounds; its own explode
and blow events must not run (no "by itself" spawn or shake on P2). Then a fog level together: P1's Blover blows the fog
away on both copies (FogBlown). Screenshots of both copies at the same host moments during each effect.

  py -I tools/bot/scenarios/effects_2p.py [--allow-others] [--min-free-gb N] [--fog-level N]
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
DOOM_SHROOM, BLOVER, DOOM_BLOVER = 11, 22, 1275
DOOM_CLOUD, DOOM_SPLAT = 25, 27   # ParticleType.Doom (BoardAction.SetDoom), ParticleType.DoomSplat (DoomBlover.BlowEffect)
NORMAL, CONE, BUCKET = 0, 2, 4
LEVEL_NIGHT = 11
LEVEL_FOG = 31   # adventure 4-1 (fog), as in the original game's order

base.STEPS = {1: "launch", 2: "night level 11 together", 3: "zombies on the lawn; the recipe Doom-shroom + Blover",
              4: "P1 fuses a DoomBlover (Doom-shroom, then Blover onto it): splats, sounds",
              5: "P1 plants a Doom-shroom: cloud, shake, sound, sprite hides", 6: "counts and hooks",
              7: "menu and the level lines in the logs", 8: "fog level together: P1's Blover blows the fog on both"}


class Effects(play.Play):
    fog_level = LEVEL_FOG

    def step(self, n):
        say(); say(f"--- step {n}: {base.STEPS[n]}"); self.mark(f"step {n}: {base.STEPS[n]}")

    def visuals(self, c):
        return self.call(c, "visuals")

    def same_moment_shots(self, label, count=10, gap_ms=150, lead_ms=600):
        """Both copies capture at the same moments of the host's clock (anim_2p): the host's effect and the friend's copy."""
        start = int(self.call("P1", "host-time")["hostMs"]) + lead_ms
        for c in COPIES:
            self.call(c, "shots-at", startHostMs=start, count=count, gapMs=gap_ms, dir=os.path.join(self.out, label, c))
        return start

    def newest_log(self, c):
        d = os.path.join(base.ROOT, c, "UserData", "FusionMP", "logs")
        return max((os.path.join(d, f) for f in os.listdir(d) if f.endswith(".log")), key=os.path.getmtime)

    def log_lines(self, c, words):
        with open(self.newest_log(c), encoding="utf-8", errors="replace") as f:
            return [ln.rstrip() for ln in f if all(w in ln for w in words)]

    def run(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.together(LEVEL_NIGHT)
        for c in COPIES:
            self.call(c, "shots-at", startHostMs=start, count=count, gapMs=gap_ms, dir=os.path.join(self.out, label, c))
        return start

    def newest_log(self, c):
        d = os.path.join(base.ROOT, c, "UserData", "FusionMP", "logs")
        return max((os.path.join(d, f) for f in os.listdir(d) if f.endswith(".log")), key=os.path.getmtime)

    def log_lines(self, c, words):
        with open(self.newest_log(c), encoding="utf-8", errors="replace") as f:
            return [ln.rstrip() for ln in f if all(w in ln for w in words)]

    def run(self, min_free_gb, allow_others):
        self.step(1)
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1,P2") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("both in", COPIES, 10)
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=LEVEL_NIGHT, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda v: v.get("gameStatus") == "InGame", 15)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)
        self.call("P1", "timescale", value=1.0)
        for c in COPIES:
            h = self.visuals(c)
            say(f"      {c} hooks: {h.get('hooks')} soundScopes={h.get('soundScopes')}")
            check(h.get("hooks") and all(h["hooks"].values()), f"{c}: every mirror visuals and sound scope hook attached")
            check(h.get("soundScopes"), f"{c}: sound scopes ready (own clicks and lawn sounds told apart)")

        self.step(3)
        made = self.fuses(DOOM_SHROOM, BLOVER)
        say(f"      Doom-shroom + Blover = {made}")
        check(made == DOOM_BLOVER, f"the game's recipe: Doom-shroom + Blover makes DoomBlover {DOOM_BLOVER} (got {made})")
        for r, t in ((0, NORMAL), (1, CONE), (2, BUCKET), (3, CONE), (4, NORMAL), (2, NORMAL)):
            got = self.call("P1", "mirror-test-spawn", kind="zombie", type=t, row=r)
            check(got.get("made"), f"P1 made zombie {t} in row {r} ({got.get('made')})")
        until("P2 shows P1's zombies", 8, lambda: (None if len(mir.living(self.call("P2", "lawn"))) >= 6 else "not yet", None))
        time.sleep(4.0)   # they walk onto the lawn

        self.step(4)
        before = self.snap()
        # The bot's "plant" places a plant as it is (no fusing), so the fusion itself is planted: the recipe above proves
        # Doom-shroom + Blover = DoomBlover. (Planting the two in turn gave a Doom-shroom that exploded and a Blover.)
        got = self.call("P1", "plant", type=DOOM_BLOVER, row=2, col=1)
        check(got.get("type") == DOOM_BLOVER, f"P1 planted a DoomBlover at 2,1 ({got})")
        cell, _ = until("the DoomBlover at 2,1 on P1", 5, lambda: (None if [q for q in self.friend_plants(None, 2, 1) if q["type"] == DOOM_BLOVER] else f"cell {self.friend_plants(None, 2, 1)}", None))
        self.same_moment_shots("doomblover", count=16, gap_ms=200, lead_ms=1500)

        def splats():
            h, f = self.delta(before)
            ok = h.get(f"sent Effect {DOOM_SPLAT}", 0) >= 1 and f.get(f"shown Effect {DOOM_SPLAT}", 0) >= 1 and f.get("shown Sound", 0) >= 1
            return (None if ok else f"since step 4: host {h} friend {f}", (h, f))
        (h, f), _ = until("P2 shows the DoomBlover's splats (type 27) and hears the host's sounds", 15, splats)
        say(f"      since step 4, host: {h}")
        say(f"      since step 4, friend: {f}")
        time.sleep(4.5)   # the shots-at burst ends

        self.step(5)
        before = self.snap()
        got = self.call("P1", "plant", type=DOOM_SHROOM, row=2, col=4)
        check(got.get("type") == DOOM_SHROOM, f"P1 planted a Doom-shroom ({got})")
        self.same_moment_shots("doom", count=14, gap_ms=120, lead_ms=300)

        def doom():
            h, f = self.delta(before)
            ok = (h.get(f"sent Effect {DOOM_CLOUD}", 0) >= 1 and f.get(f"shown Effect {DOOM_CLOUD}", 0) >= 1
                  and h.get("sent Shake", 0) >= 1 and f.get("shown Shake", 0) >= 1)
            return (None if ok else f"since step 5: host {h} friend {f}", (h, f))
        (h, f), _ = until("P2 shows the doom cloud (type 25) and shakes", 15, doom)
        time.sleep(3.0)
        h, f = self.delta(before)
        say(f"      since step 5, host: {h}")
        say(f"      since step 5, friend: {f}")
        # BoardAction.SetDoom hides the cloud's sprite only with the travel upgrade 2000 (or the board flag it checks), so a
        # plain level may send none; each one sent must be shown.
        say(f"      doom sprite hides: sent {h.get('sent EffectHide', 0)}, shown {f.get('shown EffectHide', 0)}")
        check(f.get("shown EffectHide", 0) == h.get("sent EffectHide", 0), "every doom sprite hide the host sent was shown on P2")

        self.step(6)
        h, f = self.visuals("P1")["host"], self.visuals("P2")["friend"]
        say(f"      host: {h}")
        say(f"      friend: {f}")
        for k in ("Effect", "Shake", "Sound"):
            check(h.get("sent " + k, 0) >= 1, f"the host sent {k} events ({h.get('sent ' + k, 0)})")
            check(f.get("received " + k, 0) >= 1, f"P2 received {k} events ({f.get('received ' + k, 0)})")
            check(f.get("shown " + k, 0) >= 1, f"P2 replayed {k} events ({f.get('shown ' + k, 0)})")
        missed = {k: v for k, v in f.items() if k.startswith("missed ")}
        say(f"      not shown on P2: {missed or 'none'}; own lawn sounds kept silent on P2: {f.get('soundsSilenced')}")
        check(f.get("missed Effect", 0) <= f.get("received Effect", 0) // 10, f"almost every effect shown on P2 ({missed})")
        own = self.log_lines("P2", ["by itself"])
        own_fx = [ln for ln in own if any(w in ln for w in ("ParticleManager.Spawn", "ParticleManager.SetParticle", "ScreenShake.TriggerShake", "SetDoom"))]
        say(f"      P2 'by itself' lines: {len(own)} (effects: {len(own_fx)})")
        for ln in own_fx[:5]:
            say("        " + ln)
        check(not own_fx, "P2's own explode and blow events made no effect or shake by themselves")
        say(f"      effects refused inside P2's mirror creates and upgrades (the host sends them): {f.get('effectsInMirrorCalls', 0)}")
        m = self.level("P2").get("mirror") or {}
        check(not m.get("mismatchesSent") and not m.get("failedCreates"), "no sync mismatch and nothing failed to build")

        self.step(7)
        self.soft("to menu", self.to_menu_both)
        host_line = self.log_lines("P1", ["mirror visuals this level: sent"])
        friend_line = self.log_lines("P2", ["mirror visuals this level (friend): received"])
        say(f"      P1: {host_line[-1] if host_line else 'none'}")
        say(f"      P2: {friend_line[-1] if friend_line else 'none'}")
        check(host_line and all(k in host_line[-1] for k in ("Effect", "Shake", "Sound")), "the host's level line counts Effect, Shake and Sound")
        check(friend_line and all(k in friend_line[-1] for k in ("Effect", "Shake", "Sound")), "the friend's level line counts Effect, Shake and Sound")

        self.step(8)
        self.together(self.fog_level)
        fog = {c: self.call(c, "fog") for c in COPIES}
        say(f"      fog: {fog}")
        check(all(v.get("present") for v in fog.values()), f"level {self.fog_level} has fog on both copies ({fog}); pass --fog-level for another")
        before = self.snap()
        got = self.call("P1", "plant", type=BLOVER, row=0, col=2)
        check(got.get("type") == BLOVER, f"P1 planted a Blover ({got})")
        self.same_moment_shots("blover-fog", count=12, gap_ms=250, lead_ms=600)

        def blown():
            h, f = self.delta(before)
            fg = {c: self.call(c, "fog") for c in COPIES}
            ok = h.get("sent FogBlown", 0) >= 1 and f.get("shown FogBlown", 0) >= 1 and all((v.get("appearTime") or 0) > 0 for v in fg.values())
            return (None if ok else f"host {h} friend {f} fog {fg}", (h, f, fg))
        (h, f, fg), _ = until("P2's fog is blown away with the host's", 15, blown)
        say(f"      host: {h}; friend: {f}; fog: {fg}")
        time.sleep(4.0)   # the fog has moved off on both
        fg = {c: self.call(c, "fog") for c in COPIES}
        say(f"      fog after the blow: {fg}")
        check(abs((fg["P1"].get("x") or 0) - (fg["P2"].get("x") or 0)) < 0.5, f"the fog stands at the same place on both copies ({fg})")
        self.soft("to menu", self.to_menu_both)
        self.call("P2", "leave")
        self.assert_isolated(COPIES)

    def snap(self):
        return {"P1": self.visuals("P1")["host"], "P2": self.visuals("P2")["friend"]}

    def delta(self, before):
        """The host's and the friend's counts since a snapshot (each step its own)."""
        h, f = self.visuals("P1")["host"], self.visuals("P2")["friend"]
        return ({k: v - before["P1"].get(k, 0) for k, v in h.items() if v - before["P1"].get(k, 0)},
                {k: v - before["P2"].get(k, 0) for k, v in f.items() if v - before["P2"].get(k, 0)})

    def together(self, number):
        """Both copies into adventure level `number`, P2 ready, P1 starts, P2 mirrors."""
        self.call("P1", "lobby-close")
        self.call("P1", "enter-level", type=0, number=number, timeout_s=60)
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda v: v.get("gameStatus") == "InGame", 15)
        self.wait_level("P2 mirrors", "P2", lambda v: (v.get("mirror") or {}).get("friendOn") and v.get("gameStatus") == "InGame", 30)
        self.call("P1", "timescale", value=1.0)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    ap.add_argument("--fog-level", type=int, default=LEVEL_FOG, help="an adventure level with fog (default 31)")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "effects-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            run = Effects(out_dir)
            run.fog_level = args.fog_level
            run.run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("EFFECTS RUN PASSED" if finished and clean else "EFFECTS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
