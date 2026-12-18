"""The in-level tools for a guest (owner 2026-12-09: "the tools don't work for the guest, only the host"; "every single
player have their own timer cooldown"). P1 hosts, P2 joins; a level with all four tool slots (Hotkey 1 shovel, 2 glove,
4 hammer, 5 wheelbarrow; 3 is Slow Mode). P2 is driven ONLY through real input on its own copy: injected key presses
(bot "fake-key": Input.GetKeyDown) and injected clicks (bot "fake-click": Input.mousePosition + GetMouseButtonDown) on
the slots, plants and zombies. P1 does its own uses the same way. The checks state the INTENDED behaviour, so on a mod
that still has the bugs they fail; a failed tool check is recorded and the run goes on to the next tool, and every
failure is listed at the end (then the run fails).

  py -I tools/bot/scenarios/tools_2p.py [--level N] [--type T] [--allow-others] [--min-free-gb N] [--out-dir DIR]

Steps (each check names what it expects):
  a) Shovel: P2 key 1 -> holds the shovel; clicks its own Peashooter -> gone on P1 and P2.
  b) Glove: P2 key 2 -> holds the glove; clicks a plant -> the plant is on its glove; clicks an empty cell -> moved on
     P1 and P2.
  c) Hammer: P1 clears the lawn and spawns one zombie; P2 key 4 -> holds the hammer; clicks the zombie -> hurt or killed
     on P1; P2 sees a swing: P2's own Hammer Animator changes state (or a "swings" counter on bot "tools" Hammer grows,
     if a fix adds one; a fix that shows the swing another way needs swung()/swing_checks widened). Only judged when
     P1's animator shows a swing too.
  d) Wheelbarrow: P2 key 5; clicks a plant -> lifted (gone from its cell on P1 and P2, carried on P2's barrow, kept
     by P1 as P2's own load while P1's barrow stays empty, still carried 9 s later); slot click; clicks another cell ->
     placed there on P1 and P2.
  Plants are clicked where the game's own raycast finds them (bot "plant-point"), not at the tile's box point.
  e) Per tool, per-player cooldowns, judged only when P2's pick-up and use worked: P2's slot recharges after its use
     (its read right after, or its per-frame trace); P1's same tool shows no recharge in any frame of P2's use; P2's
     slot click right after (only when the read just before shows it recharging) does not pick the tool up; P1 then
     uses its own (P2's timer still running is logged, a timer that already ended is a setup note). Whether a tool
     recharges at all comes from the game's code (glove, hammer, wheelbarrow), the shovel's from P1's own use trace.
  f) Slow Mode: P2's slow key -> P1 and P2 stay at P1's speed in every traced frame (a guest must not change the shared
     speed; the number of slow-key handlers on each copy is logged, more than one makes the guest check unjudged);
     P1's slow key -> both at 0.2; again -> both back.
  Hotkeys are the copy's own (KeyCodeManager, reported by bot "tools"). The lawn is cleared (bot "kill-zombies") before
  and after each tool; a test plant lost anyway is a setup note, not a tool failure. A missing slot, a level without a
  card screen, a missing Peashooter card or a hand that cannot be emptied stop the run as setup problems.
  g) No sync mismatch (the same check battle_2p uses).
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
import play_2p as play  # noqa: E402

mir, lvl, base = play.mir, play.lvl, play.base
COPIES = play.COPIES
say, check, until, Failure = base.say, base.check, base.until, base.Failure
PEASHOOTER, SUNFLOWER, WALLNUT = play.PEASHOOTER, play.SUNFLOWER, play.WALLNUT
ZOMBIE = 0   # the plain zombie

STEPS = {
    1: "snapshot the owner save, launch P1 and P2, names, lobbies",
    2: "P1 hosts, P2 joins; the level; P1 picks Sunflower, P2 picks Peashooter; start; all four tools on both copies",
    3: "shovel (P2 key 1): P2's own Peashooter shovelled on both; per-player cooldown; P1's own shovel",
    4: "glove (P2 key 2): pick a plant, put it on an empty cell, moved on both; per-player cooldown; P1's own glove",
    5: "hammer (P2 key 4): a zombie hurt on the host, a swing on the guest; per-player cooldown; P1's own hammer",
    6: "wheelbarrow (P2 key 5): lift a plant (gone, carried), slot click, place it on another cell; per-player cooldown; P1's own",
    7: "Slow Mode (key 3): a guest's key leaves the shared speed alone; the host's key slows both and back",
    8: "no sync mismatch; the list of failures; back to the menu",
}
base.STEPS = STEPS
# 4.2's default hotkeys; the copy's own (KeyCodeManager, bot "tools" keys) are used when it reports them.
DEFAULT_KEYS = {"Shovel": 1, "Glove": 2, "Slow": 3, "Hammer": 4, "Wheel": 5}
# Recharge after a use, from 4.2's code (ISIL): Mouse.StartPlantGloveCooldown, Hammer.AnimCrush (CD=0 on a hit),
# Wheel.Use on unloading (CD=0). The shovel's is not known from the code: taken from P1's own use (its trace).
RECHARGES = {"Shovel": None, "Glove": True, "Hammer": True, "Wheel": True}
# The per-frame trace's fields for each tool's recharge (bot "tool-trace").
TRACE_KEYS = {"Shovel": ("sCd", "sAv"), "Glove": ("gCd", "gAv"), "Hammer": ("hCd", "hAv"), "Wheel": ("wCd", "wAv")}
TRACE_FRAMES = 1200                   # a tool's whole use, reply waits included (the probe keeps at most 1800)
# Cells (row, col). Rows 1..3 only (adventure lawns open these first); zombies come in row 2 for the hammer.
P2_OWN = (3, 0)                       # P2's own Peashooter (planted by P2's card), shovelled by P2
P1_SHOVEL = (3, 1)                    # a Wall-nut P1 shovels itself
GLOVE_P2 = ((1, 1), (1, 3))           # P2 moves a Wall-nut from, to
GLOVE_P1 = ((3, 2), (3, 4))
WHEEL_P2 = ((1, 5), (1, 7))
WHEEL_P1 = ((3, 6), (3, 7))
ZOMBIE_ROW, ZOMBIE_X = 2, 3.5
DROP_CELL = (2, 0)                    # a right-click here drops whatever the hand holds


class SetupError(Failure):
    """The test's own setup broke (a hand that cannot be emptied, a missing slot): not a tool bug."""


class Tools(play.Play):
    def __init__(self, out_dir, level, level_type):
        super().__init__(out_dir)
        self.level_no, self.level_type = level, level_type
        self.failures, self.unobservable, self.setup_notes = [], [], []
        self.keys = {}
        self.cells = {}
        self.traces = {}

    # ------------------------------------------------------------ recording

    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def expect(self, ok, what):
        """A check that does not stop the run: recorded, listed at the end."""
        if ok:
            say(f"  ok: {what}")
        else:
            say(f"  FAIL: expected: {what}")
            self.failures.append(what)
        return bool(ok)

    def setup_lost(self, what):
        """Something the test set up is gone for a reason that is not the tool under test (a natural zombie, a timer
        that ran out before the harness looked): listed apart from the tool failures."""
        say(f"  SETUP: {what}")
        self.setup_notes.append(what)

    def expect_until(self, what, timeout_s, probe):
        """until() that records instead of raising. probe() -> (problem or None, value). Returns (ok, value)."""
        start = time.monotonic()
        problem, value = None, None
        while True:
            try:
                problem, value = probe()
            except Exception as e:  # noqa: BLE001 - a busy copy: try again until the limit
                problem, value = f"error {e}", None
            if problem is None:
                say(f"  ok: {what} ({time.monotonic() - start:.2f} s)")
                return True, value
            if time.monotonic() - start > timeout_s:
                say(f"  FAIL: expected: {what} within {timeout_s} s; {problem}")
                self.failures.append(f"{what} ({problem})")
                return False, value
            time.sleep(0.1)

    def clear_zombies(self):
        """The level's own waves are not stopped: every zombie on P1 goes (bot "kill-zombies"), so the test's plants
        stay and only the test's own zombie is on the lawn."""
        got = self.call("P1", "kill-zombies")
        if got.get("killed"):
            say(f"      P1 kill-zombies: {got.get('killed')}")

    def part(self, label, fn):
        """One tool's step: an exception is a recorded failure; the hands are emptied and the run goes on. A hand that
        cannot be emptied stops the tool steps (SetupError): every later step would fail for that reason."""
        self.soft("kill-zombies", self.clear_zombies)
        try:
            fn()
        except SetupError:
            raise
        except Exception as e:  # noqa: BLE001
            say(f"  FAIL: {label} stopped: {e}")
            say(traceback.format_exc())
            self.failures.append(f"{label} stopped: {e}")
        for c in COPIES:
            try:
                self.drop(c)
            except SetupError:
                raise
            except Exception as e:  # noqa: BLE001 - a busy copy: the next step's own checks show it
                say(f"      (drop {c} failed, recorded) {e}")
        self.soft("kill-zombies", self.clear_zombies)
        self.soft("shots", lambda: self.shots(label.replace(" ", "-") + "-end"))

    # ------------------------------------------------------------ reading

    def tools(self, c):
        return self.call(c, "tools")

    def tool(self, c, name):
        return (self.tools(c).get("tools") or {}).get(name) or {}

    def held(self, c):
        return ((self.tools(c).get("mouse") or {}).get("tool"))

    def hand(self, c):
        return self.tools(c).get("mouse") or {}

    @staticmethod
    def ready(t):
        return bool(t.get("available")) and (t.get("cd") or 0) >= (t.get("fullCd") or 0)

    @staticmethod
    def recharging(t):
        return not t.get("available") and (t.get("cd") or 0) < (t.get("fullCd") or 0)

    @staticmethod
    def brief(t):
        return f"cd {t.get('cd')}/{t.get('fullCd')} coolSpeed {t.get('coolSpeed')} available {t.get('available')} pickedUp {t.get('pickedUp')}"

    @staticmethod
    def traced_recharge(samples, name, full_cd, after_hand_empty=False):
        """The frames of a tool-trace where the tool recharges (cd below its full time, or not usable). With
        after_hand_empty, only frames after the hand held something and then was empty again (the use is over)."""
        cd_key, av_key = TRACE_KEYS[name]
        out, held_seen = [], False
        for s in samples or []:
            if after_hand_empty:
                if s.get("item"):
                    held_seen = True
                    continue
                if not held_seen:
                    continue
            cd, av = s.get(cd_key), s.get(av_key)
            if cd is not None and full_cd and cd < full_cd - 0.01 and av is not True:   # as recharging(): both
                out.append(s)
        return out

    def at(self, c, cell, plant_type=None):
        r, col = cell
        return [p for p in self.play(c).get("plants") or [] if p["row"] == r and p["col"] == col and (plant_type is None or p["type"] == plant_type)]

    def zombies(self, c):
        return [z for z in self.call(c, "lawn").get("zombies") or [] if z.get("status") != "Dying" and (z.get("health") or 0) > 0]

    def need(self, cell, plant_type, what, replant=True):
        """The test's plant is still there on both copies before a use; else a setup note, one re-plant, and False when
        that did not bring it back (the use is then skipped: not a tool failure)."""
        if self.at("P1", cell, plant_type) and self.at("P2", cell, plant_type):
            return True
        self.setup_lost(f"{what}: the plant {plant_type} at {cell} was gone before the use (P1 {self.at('P1', cell)}, P2 {self.at('P2', cell)}); "
                        + ("planted again" if replant else "the use is skipped"))
        self.clear_zombies()
        if not replant:
            return False
        try:
            self.host_plant(plant_type, cell)
            return True
        except Exception as e:  # noqa: BLE001
            self.setup_lost(f"{what}: re-planting at {cell} failed ({e}); the use is skipped")
            return False

    # ------------------------------------------------------------ input

    def cell_xy(self, cell):
        if cell not in self.cells:
            w = self.call("P1", "box-world", row=cell[0], col=cell[1])
            self.cells[cell] = (w["x"], w["y"])
        return self.cells[cell]

    def key_of(self, c, name):
        """The copy's own KeyCode number for the tool (an int), else 4.2's default digit (a one-letter string, which
        fake-key reads as Alpha0..9)."""
        return self.keys.get(c, {}).get(name) or str(DEFAULT_KEYS[name])

    def key(self, c, name, wait=0.4):
        self.call(c, "fake-key", key=self.key_of(c, name))
        time.sleep(wait)

    def click_cell(self, c, cell, wait=0.5):
        x, y = self.cell_xy(cell)
        self.click(c, x, y, wait=wait)

    def click_plant(self, c, cell, wait=0.5):
        """A real click on the plant on a cell, where the game's own pick (Physics2D.RaycastAll at the pointer) finds it
        (bot "plant-point" on that copy). The tile's box point can miss the plant's collider: the host's own shovel and
        glove picked nothing there (run 2026-12-09). A copy where no point hits clicks the box point (logged)."""
        pt = self.call(c, "plant-point", row=cell[0], col=cell[1])
        if not pt.get("hit"):
            say(f"      {c}: no click point on {cell} reaches a plant's collider ({pt.get('tried')}); the tile's box point is clicked")
        self.click(c, pt["x"], pt["y"], wait=wait)

    def slot_xy(self, c, name):
        """Where to click the tool's slot: the tool's own position while it sits in its slot (the spot every earlier
        scenario clicked), its slot's position while it is out of it."""
        t = self.tool(c, name)
        if t.get("inSlot") or "slotX" not in t:
            return t.get("x"), t.get("y")
        return t.get("slotX"), t.get("slotY")

    def click_slot(self, c, name, wait=0.5):
        x, y = self.slot_xy(c, name)
        self.click(c, x, y, wait=wait)

    def pick(self, c, name, how="key"):
        """Picks the tool up by its hotkey or its slot; returns whether the hand then holds it."""
        if how == "key":
            self.key(c, name)
        else:
            self.click_slot(c, name)
        way = f"key {self.key_of(c, name)}" if how == "key" else "a click on its slot"
        ok, _ = self.expect_until(f"{c} holds the {name} after {way}", 2,
                                  lambda: (None if self.held(c) == name else f"hand {self.hand(c)}; {name} {self.brief(self.tool(c, name))}", None))
        return ok

    def drop(self, c):
        """Empties the hand with the game's put-down (a right-click; Mouse.MouseClick -> PutDownItem), twice if needed.
        The hotkey does not put a held tool down (InGameTool.OnClick returns while isPickUp). A hand still full stops
        the tool steps with a SetupError naming the cause."""
        if not self.held(c) and self.hand(c).get("plantOnGlove", -1) in (-1, None):
            return
        x, y = self.cell_xy(DROP_CELL)
        for _ in range(2):
            self.call(c, "fake-click", x=x, y=y, button=1)
            time.sleep(0.5)
            if not self.held(c):
                return
        raise SetupError(f"setup: {c}'s hand cannot be emptied by a right-click ({self.hand(c)}); later steps would fail for that reason")

    def wait_reply(self, n0, what, timeout_s=6):
        return self.expect_until(f"the host answered P2's {what}", timeout_s, lambda: (None if self.reply_count() > n0 else "no reply", self.play("P2")))

    def host_plant(self, plant_type, cell):
        got = self.call("P1", "plant", type=plant_type, row=cell[0], col=cell[1], free=1)
        say(f"      P1 plants {plant_type} at {cell}: {got}")
        until(f"P2's lawn shows the plant at {cell}", 6, lambda: (None if self.at("P2", cell, plant_type) else "not yet", None))

    def trace_start(self, copies):
        for c in copies:
            self.call(c, "tool-trace", frames=TRACE_FRAMES)

    def trace_read(self, c, label):
        got = self.call(c, "tool-trace").get("samples") or []
        self.traces[label] = got
        return got

    # ------------------------------------------------------------ one tool, both players

    def per_player(self, name, p2_use, p1_use, extra_checks=None):
        """e): P2 uses its tool (p2_use returns True only when its effect checks passed), its slot recharges, P1's does
        not; P2's slot click while its own timer runs picks nothing up; P1 uses its own while P2's still recharges
        (p1_use returns whether it worked). The cooldown checks are only judged when P2's pick-up and use worked; the
        per-frame traces (bot "tool-trace") catch a short timer between two bot reads."""
        pre1, pre2 = self.tool("P1", name), self.tool("P2", name)
        full = pre2.get("fullCd") or pre1.get("fullCd") or 0
        say(f"      before: P1 {self.brief(pre1)} | P2 {self.brief(pre2)}")
        self.expect(self.ready(pre2), f"P2's {name} is ready before its first use ({self.brief(pre2)})")
        self.expect(self.ready(pre1), f"P1's {name} is ready before P2's use ({self.brief(pre1)})")
        self.trace_start(COPIES)
        used = False
        if self.pick("P2", name, "key"):
            used = bool(p2_use())
        # At once: P2's slot state, then (if it recharges) P2 tries again by the slot, before anything slow.
        a2 = self.tool("P2", name)
        retry_judged, retry_held, retry_state = False, False, a2
        if used and self.recharging(a2):
            retry_judged = True
            self.click_slot("P2", name, wait=0.4)
            retry_held = self.held("P2") == name
            retry_state = self.tool("P2", name)
        a1 = self.tool("P1", name)
        mid2 = self.tool("P2", name)
        tr2 = self.trace_read("P2", f"{name}-P2-during-P2-use")
        tr1 = self.trace_read("P1", f"{name}-P1-during-P2-use")
        say(f"      right after P2's use (worked: {used}): P1 {self.brief(a1)} | P2 {self.brief(a2)}; P2 just before P1's use {self.brief(mid2)}")
        self.drop("P2")
        self.soft("shots", lambda: self.shots(f"{name.lower()}-p2-used"))
        # P1 uses its own.
        self.trace_start(["P1"])
        ok1 = bool(p1_use())
        b1 = self.tool("P1", name)
        tr1own = self.trace_read("P1", f"{name}-P1-own-use")
        p1_recharged = bool(self.traced_recharge(tr1own, name, pre1.get("fullCd") or full, after_hand_empty=True)) or not self.ready(b1)
        self.expect(ok1, f"P1 used its own {name} (with P2's own timer running or just run)")
        say(f"      after P1's own use: P1 {self.brief(b1)}; P1's trace shows a recharge: {p1_recharged}")
        recharges = RECHARGES[name]
        if recharges is None:
            recharges = p1_recharged if ok1 else None
            say(f"      recharge after a use taken from P1's own use: {recharges}")
        elif not full:
            recharges = False
            say(f"      {name} fullCd is 0 here: no recharge to judge")
        elif ok1 and not p1_recharged:
            self.unobservable.append(f"{name}: the game's code recharges it after a use, but P1's own use showed no recharge in its trace (fullCd {full}, coolSpeed {pre1.get('coolSpeed')})")
        say(f"      {name}: fullCd {full}, coolSpeed P1 {pre1.get('coolSpeed')} P2 {pre2.get('coolSpeed')}; recharges after a use: {recharges}")
        if not used:
            self.unobservable.append(f"{name} per-player cooldown not judged: P2's pick-up or use failed (its own failure is listed)")
        elif recharges is None:
            self.unobservable.append(f"{name}: whether it recharges after a use is unknown (P1's own use failed), so P2's recharge was not judged")
        elif recharges:
            p2_rec = self.traced_recharge(tr2, name, full, after_hand_empty=True)
            self.expect(self.recharging(a2) or p2_rec, f"after P2's own {name} use, P2's slot recharges (P2 right after {self.brief(a2)}; recharging frames in P2's trace {len(p2_rec)})")
            p1_rec = self.traced_recharge(tr1, name, pre1.get("fullCd") or full)
            self.expect(not p1_rec and self.ready(a1), f"P1's own {name} stays ready while P2 uses P2's (one timer per player; P1 after {self.brief(a1)}; P1 recharging frames {len(p1_rec)}, first {p1_rec[:1]})")
            if retry_judged:
                self.expect(not retry_held, f"P2's {name} cannot be picked up again while P2's own timer runs (picked up: {retry_held}; before the click {self.brief(a2)}, after {self.brief(retry_state)})")
                if self.recharging(mid2):
                    say(f"  ok: P2's {name} still recharging when P1 used its own")
                else:
                    self.setup_lost(f"{name}: P2's timer ended before P1's use (fullCd {full}), so 'P1 uses its own while P2's recharges' was shown only as 'just after'")
            elif p2_rec:
                self.setup_lost(f"{name}: P2's slot recharged (trace) but was ready again before the harness's retry click (fullCd {full}); the retry was not judged")
        else:
            say(f"      no recharge for the {name} in this level: no cooldown checks for it")
        if extra_checks:
            extra_checks()

    # ------------------------------------------------------------ the tools

    def shovel(self):
        owned = self.at("P1", P2_OWN, PEASHOOTER)
        if not (owned and owned[0]["owner"] == 1):
            self.setup_lost(f"shovel: P2's own Peashooter is not at {P2_OWN} on P1 with owner P2 ({owned}); the shovel step is skipped")
            return
        self.host_plant(WALLNUT, P1_SHOVEL)

        def p2_use():
            if not self.need(P2_OWN, PEASHOOTER, "shovel (P2)", replant=False):   # a host re-plant would not be P2's own
                return False
            n0 = self.reply_count()
            self.click_plant("P2", P2_OWN, wait=0.3)
            r, _ = self.wait_reply(n0, "shovel")
            g1, _ = self.expect_until(f"P2's Peashooter at {P2_OWN} gone on P1", 4, lambda: (None if not self.at("P1", P2_OWN) else f"{self.at('P1', P2_OWN)}", None))
            g2, _ = self.expect_until(f"P2's Peashooter at {P2_OWN} gone on P2", 4, lambda: (None if not self.at("P2", P2_OWN) else f"{self.at('P2', P2_OWN)}", None))
            return r and g1 and g2

        def p1_use():
            if not self.need(P1_SHOVEL, WALLNUT, "shovel (P1)"):
                return False
            if not self.pick("P1", "Shovel", "slot"):
                return False
            self.click_plant("P1", P1_SHOVEL, wait=0.5)
            ok, _ = self.expect_until(f"P1's own shovel: the Wall-nut at {P1_SHOVEL} gone on P1 and P2", 4,
                                      lambda: (None if not self.at("P1", P1_SHOVEL) and not self.at("P2", P1_SHOVEL) else "still there", None))
            return ok
        self.per_player("Shovel", p2_use, p1_use)

    def glove(self):
        (f2, t2), (f1, t1) = GLOVE_P2, GLOVE_P1
        self.host_plant(WALLNUT, f2)
        self.host_plant(WALLNUT, f1)

        def p2_use():
            if not self.need(f2, WALLNUT, "glove (P2)"):
                return False
            self.click_plant("P2", f2, wait=0.4)
            h, _ = self.expect_until(f"P2's glove holds the Wall-nut from {f2}", 2,
                                     lambda: (None if self.hand("P2").get("plantOnGlove") == WALLNUT else f"hand {self.hand('P2')}", None))
            n0 = self.reply_count()
            self.click_cell("P2", t2, wait=0.3)
            r, _ = self.wait_reply(n0, "glove move")
            m1, _ = self.expect_until(f"the Wall-nut moved {f2} -> {t2} on P1", 4, lambda: (None if self.at("P1", t2, WALLNUT) and not self.at("P1", f2) else f"from {self.at('P1', f2)} to {self.at('P1', t2)}", None))
            m2, _ = self.expect_until(f"the Wall-nut moved {f2} -> {t2} on P2", 4, lambda: (None if self.at("P2", t2, WALLNUT) and not self.at("P2", f2) else f"from {self.at('P2', f2)} to {self.at('P2', t2)}", None))
            return h and r and m1 and m2

        def p1_use():
            if not self.need(f1, WALLNUT, "glove (P1)"):
                return False
            if not self.pick("P1", "Glove", "slot"):
                return False
            self.click_plant("P1", f1, wait=0.4)
            if not self.expect(self.hand("P1").get("plantOnGlove") == WALLNUT, f"P1's glove holds the Wall-nut from {f1} ({self.hand('P1')})"):
                return False
            self.click_cell("P1", t1, wait=0.5)
            ok, _ = self.expect_until(f"P1's own glove: the Wall-nut moved {f1} -> {t1} on P1 and P2", 4,
                                      lambda: (None if self.at("P1", t1, WALLNUT) and self.at("P2", t1, WALLNUT) and not self.at("P1", f1) and not self.at("P2", f1) else "not moved", None))
            return ok
        self.per_player("Glove", p2_use, p1_use)

    def spawn_zombie(self):
        """Clears the lawn first, so the spawned zombie is the only one (no leftover or natural zombie to confuse the
        hit check)."""
        self.clear_zombies()
        got = self.call("P1", "mirror-test-spawn", kind="zombie", type=ZOMBIE, row=ZOMBIE_ROW, x=ZOMBIE_X)
        say(f"      P1 spawns a zombie in row {ZOMBIE_ROW} at x {ZOMBIE_X}: {got}")
        near = lambda c: [z for z in self.zombies(c) if z.get("row") == ZOMBIE_ROW and abs(z.get("x", 99) - ZOMBIE_X) < 1.5]
        until("both lawns show the zombie", 6, lambda: (None if near("P1") and near("P2") else f"P1 {len(near('P1'))} P2 {len(near('P2'))}", None))
        return near

    @staticmethod
    def hp(z):
        return (z.get("health") or 0) + (z.get("armor1") or 0) + (z.get("armor2") or 0)

    def aim(self, c, near):
        """The zombie nearest the spawn spot as copy c sees it, and the click spot on it (hammer_2p: the hit box is above)."""
        zs = near(c)
        if not zs:
            return None, None
        z = min(zs, key=lambda q: abs(q.get("x", 99) - ZOMBIE_X))
        return z, (z["x"] - 0.15, z["y"] + 1.8)

    def hurt_on_p1(self, target):
        """target as P1 saw it before the click (the only zombie on the lawn): hurt or gone on P1."""
        def probe():
            same = [a for a in self.zombies("P1") if a.get("type") == target.get("type") and a.get("row") == target.get("row") and abs(a.get("x", 0) - target.get("x", 0)) < 1.2]
            if not same or min(self.hp(a) for a in same) < self.hp(target):
                return None, same
            return f"hp {self.hp(target)} -> {[self.hp(a) for a in same]}", same
        return probe

    @staticmethod
    def swung(samples):
        """A swing in a trace: the hammer's animator state changes during it."""
        hashes = [s.get("hAnim") for s in samples or [] if s.get("hAnim") is not None]
        return len(set(hashes)) > 1, sorted(set(hashes))

    def hammer(self):
        near = self.spawn_zombie()
        swings0 = {}

        def p2_use():
            target1, _ = self.aim("P1", near)
            _, spot = self.aim("P2", near)
            if spot is None or target1 is None:
                self.setup_lost("hammer (P2): no zombie to aim at")
                return False
            swings0["P2"] = self.tool("P2", "Hammer").get("swings")
            n0 = self.reply_count()
            self.click("P2", spot[0], spot[1], wait=0.3)
            r, _ = self.wait_reply(n0, "hammer")
            hit, _ = self.expect_until("P2's hammer hurt or killed the zombie on P1", 3, self.hurt_on_p1(target1))
            time.sleep(1.0)
            say(f"      replies {self.play('P2').get('replies')}; text \"{self.play('P2').get('lastText')}\"")
            return r and hit

        def p1_use():
            near1 = self.spawn_zombie()   # kills what is left of P2's zombie first: P1's own hit is on a fresh zombie
            target, spot = self.aim("P1", near1)
            if spot is None:
                self.setup_lost("hammer (P1): no zombie to aim at")
                return False
            if not self.pick("P1", "Hammer", "key"):
                return False
            self.click("P1", spot[0], spot[1], wait=0.5)
            ok, _ = self.expect_until("P1's own hammer hurt or killed its zombie", 3, self.hurt_on_p1(target))
            time.sleep(1.0)
            return ok

        def swing_checks():
            tr = self.traces
            with open(os.path.join(self.out, "hammer-traces.json"), "w", encoding="utf-8") as f:
                json.dump({k: v for k, v in tr.items() if k.startswith("Hammer")}, f, indent=1)
            host_swing, h1 = self.swung(tr.get("Hammer-P1-during-P2-use"))
            own_swing, h0 = self.swung(tr.get("Hammer-P1-own-use"))
            guest_swing, h2 = self.swung(tr.get("Hammer-P2-during-P2-use"))
            s_before, s_after = swings0.get("P2"), self.tool("P2", "Hammer").get("swings")
            counted = s_before is not None and s_after is not None and s_after > s_before
            say(f"      hammer animator states: P1 during P2's swing {h1}, P1's own swing {h0}, P2 during its swing {h2}; P2 swings counter {s_before} -> {s_after}")
            # Judged by P2's own Hammer Animator (the guest's hammer plays the game's swing), or by a "swings" counter
            # on bot "tools" Hammer if a fix that draws its own swing sprite adds one. A fix that shows a swing some
            # other way needs this check widened.
            if host_swing or own_swing or counted:
                self.expect(guest_swing or counted, f"P2 sees its own swing: P2's hammer animator changes state during it, or tools Hammer.swings grows (P2 states {h2}; host {h1 or h0}; swings {s_before} -> {s_after})")
            else:
                self.unobservable.append("hammer swing on P2: the hammer animator showed no state change even on P1's own swing, so the swing is not measurable this way (see hammer-traces.json and the screenshots)")
        self.per_player("Hammer", p2_use, p1_use, swing_checks)

    def wheel(self):
        (f2, t2), (f1, t1) = WHEEL_P2, WHEEL_P1
        self.host_plant(WALLNUT, f2)
        self.host_plant(WALLNUT, f1)

        def p2_use():
            if not self.need(f2, WALLNUT, "wheelbarrow (P2)"):
                return False
            self.click_plant("P2", f2, wait=0.3)
            seen = {}

            def lifted():
                seen["p1"], seen["p2"], seen["w"] = self.at("P1", f2), self.at("P2", f2), self.tool("P2", "Wheel")
                ok = not seen["p1"] and not seen["p2"] and (seen["w"].get("carried") == WALLNUT or seen["w"].get("picture"))
                return (None if ok else "not lifted", None)
            lift, _ = self.expect_until(f"P2's wheelbarrow lifted the Wall-nut from {f2}", 2.5, lifted)
            self.expect(not seen.get("p1"), f"the Wall-nut left {f2} on P1 ({seen.get('p1')})")
            self.expect(not seen.get("p2"), f"the Wall-nut left {f2} on P2 ({seen.get('p2')})")
            w = seen.get("w") or {}
            self.expect(w.get("carried") == WALLNUT or w.get("picture"), f"P2's barrow shows the carried Wall-nut (carried {w.get('carried')}, picture {w.get('picture')})")
            self.soft("shots", lambda: self.shots("wheel-p2-carrying"))
            # The load is P2's own, on the host too (owner 2026-12-09): the host's own barrow stays empty, and the load
            # has no time limit (the old mod forgot it after 8 s).
            loads = self.tools("P1").get("friendLoads")
            self.expect(loads == 1, f"P1 keeps P2's load as P2's own barrow (friendLoads {loads})")
            hw = self.tool("P1", "Wheel")
            self.expect(hw.get("carried") in (-1, None) and not hw.get("picture"), f"P1's own barrow stays empty (carried {hw.get('carried')}, picture {hw.get('picture')})")
            time.sleep(9.0)
            w9 = self.tool("P2", "Wheel")
            self.expect(w9.get("carried") == WALLNUT and self.tools("P1").get("friendLoads") == 1,
                        f"P2's barrow still carries the Wall-nut after 9 s (carried {w9.get('carried')}; P1 friendLoads {self.tools('P1').get('friendLoads')})")
            if not self.pick("P2", "Wheel", "slot"):
                return False
            n0 = self.reply_count()
            self.click_cell("P2", t2, wait=0.3)
            r, _ = self.wait_reply(n0, "wheelbarrow")
            p1, _ = self.expect_until(f"the Wall-nut placed at {t2} on P1 (and not at {f2})", 4, lambda: (None if self.at("P1", t2, WALLNUT) and not self.at("P1", f2) else f"{f2}: {self.at('P1', f2)}, {t2}: {self.at('P1', t2)}", None))
            p2, _ = self.expect_until(f"the Wall-nut placed at {t2} on P2 (and not at {f2})", 4, lambda: (None if self.at("P2", t2, WALLNUT) and not self.at("P2", f2) else f"{f2}: {self.at('P2', f2)}, {t2}: {self.at('P2', t2)}", None))
            w = self.tool("P2", "Wheel")
            empty = self.expect(w.get("carried") in (-1, None) and not w.get("picture"), f"P2's barrow is empty again (carried {w.get('carried')}, picture {w.get('picture')})")
            return lift and r and p1 and p2 and empty

        def p1_use():
            if not self.need(f1, WALLNUT, "wheelbarrow (P1)"):
                return False
            if not self.pick("P1", "Wheel", "key"):
                return False
            self.click_plant("P1", f1, wait=0.5)
            w = self.tool("P1", "Wheel")
            if not self.expect(w.get("carried") == WALLNUT and not self.at("P1", f1), f"P1's own barrow carries the Wall-nut from {f1} (carried {w.get('carried')}, cell {self.at('P1', f1)})"):
                return False
            if not self.pick("P1", "Wheel", "key"):
                return False
            self.click_cell("P1", t1, wait=0.5)
            ok, _ = self.expect_until(f"P1's own wheelbarrow: the Wall-nut placed at {t1} on P1 and P2", 4,
                                      lambda: (None if self.at("P1", t1, WALLNUT) and self.at("P2", t1, WALLNUT) and not self.at("P2", f1) else "not placed", None))
            return ok
        self.per_player("Wheel", p2_use, p1_use)

    def slow(self):
        t1, t2 = self.tools("P1"), self.tools("P2")
        base_speed = t1.get("timeScale")
        h1, h2 = t1.get("slowHandlers") or {}, t2.get("slowHandlers") or {}
        say(f"      speed before: P1 {base_speed}, P2 {t2.get('timeScale')}, P1 config {t1.get('gameSpeed')}; slow-key handlers P1 {h1}, P2 {h2}")
        if h2.get("total") != 1:
            self.unobservable.append(f"Slow Mode on P2: {h2.get('total')} active handlers for the slow key on P2 ({h2}); one press may toggle twice, so 'P2's key changes no speed' could pass with nothing blocking the guest")
        if h1.get("total") != 1:
            self.unobservable.append(f"Slow Mode on P1: {h1.get('total')} active handlers for the slow key on P1 ({h1}); the host's 0.2 is not from a single handler")
        # Every frame on both copies (bot "tool-trace" ts): a wrong guest slowdown lasts only until the host's next board
        # state, shorter than two bot reads.
        for c in COPIES:
            self.call(c, "tool-trace", frames=240)
        self.key("P2", "Slow", wait=0.1)
        samples = []
        end = time.monotonic() + 2.0
        while time.monotonic() < end:
            samples.append((self.tools("P1").get("timeScale"), self.tools("P2").get("timeScale")))
            time.sleep(0.1)
        fr1, fr2 = self.trace_read("P1", "slow-P1"), self.trace_read("P2", "slow-P2")
        bad = [(a, b) for a, b in samples if abs(a - base_speed) >= 0.01 or abs(b - a) >= 0.01]
        bad1 = [s.get("ts") for s in fr1 if s.get("ts") is not None and abs(s["ts"] - base_speed) >= 0.01]
        bad2 = [(s.get("f"), s.get("ts")) for s in fr2 if s.get("ts") is not None and abs(s["ts"] - base_speed) >= 0.01]
        say(f"      frames traced: P1 {len(fr1)}, P2 {len(fr2)}")
        blocked = self.tools("P2").get("slowBlocked")
        self.expect((blocked or 0) > 0, f"P2's slow mode is refused on P2 itself (slowBlocked {blocked})")
        self.expect(not bad and not bad1 and not bad2 and fr2,
                    f"P2's key changes no speed: P1 stays {base_speed} and P2 equals it in every frame (bot looks differing {len(bad)} of {len(samples)}; P1 frames off {len(bad1)}; P2 frames off {len(bad2)} of {len(fr2)}, e.g. {bad2[:3]})")
        t1, t2 = self.tools("P1").get("timeScale"), self.tools("P2").get("timeScale")
        self.soft("shots", lambda: self.shots("slow-p2-key"))
        if abs(t2 - t1) >= 0.01:   # put P2 back for the host's part
            self.key("P2", "Slow", wait=1.0)
            say(f"      P2 pressed slow again: P2 now {self.tools('P2').get('timeScale')}")
        self.key("P1", "Slow", wait=0.3)
        self.expect_until("P1's key slows both copies to 0.2 (a key handled twice would leave P1 unchanged)", 3,
                          lambda: (lambda a, b: (None if abs(a - 0.2) < 0.01 and abs(b - 0.2) < 0.01 else f"P1 {a} P2 {b}", None))(self.tools("P1").get("timeScale"), self.tools("P2").get("timeScale")))
        self.soft("shots", lambda: self.shots("slow-p1-on"))
        self.key("P1", "Slow", wait=0.3)
        self.expect_until(f"P1's key again puts both back at {base_speed}", 3,
                          lambda: (lambda a, b: (None if abs(a - base_speed) < 0.01 and abs(b - base_speed) < 0.01 else f"P1 {a} P2 {b}", None))(self.tools("P1").get("timeScale"), self.tools("P2").get("timeScale")))

    # ------------------------------------------------------------ the run

    def enter(self):
        self.call("P1", "enter-level", type=self.level_type, number=self.level_no, timeout_s=60)

        def where():
            lv = self.level("P2")
            if lv.get("onCardScreen") and lv.get("phase") == "Picking":
                return None, "cards"
            if (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame":
                return None, "running"
            return "loading", None
        state, _ = until("P2 on the card screen or in the level", 60, where)
        check(state == "cards", f"setup: level {self.level_type}/{self.level_no} has a card screen (P2 must pick a Peashooter for the shovel step); use --level N")
        p2 = self.level("P2")
        lib2 = [int(x) for x in p2.get("library") or []]
        say(f"      P1 pick Sunflower: {self.call('P1', 'pick', plant=SUNFLOWER, extra=False)}")
        check(PEASHOOTER in lib2, "setup: Peashooter is in P2's library")
        say(f"      P2 pick Peashooter: {self.call('P2', 'pick', plant=PEASHOOTER, extra=False)}")
        self.call("P2", "start")
        self.wait_level("P1 sees P2 ready", "P1", lambda lv: any(p["id"] == 1 and p["ready"] for p in lv.get("players") or []), 8)
        self.call("P1", "start")
        self.wait_level("P1's level runs", "P1", lambda lv: lv.get("gameStatus") == "InGame", 20)
        self.wait_level("P2 mirrors", "P2", lambda lv: (lv.get("mirror") or {}).get("friendOn") and lv.get("gameStatus") == "InGame", 30)
        until("P2's friend play on", 10, lambda: (None if self.play("P2").get("friendActive") else "off", None))

    def run(self, min_free_gb, allow_others=False):
        say(); say(f"--- step 1: {STEPS[1]}")
        cmd = base.pwsh(base.LAUNCH, "-Copies", ",".join(COPIES)) + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()

        self.step(2)
        self.call("P1", "host", port=lvl.PORT, password=lvl.PASSWORD)
        self.join("P2")
        self.wait_session("P1 and P2 in one session", COPIES, 10)
        self.call("P1", "lobby-close")
        self.enter()
        speed = self.tools("P1").get("gameSpeed") or 1.0
        self.call("P1", "timescale", value=speed)   # the player's own speed (a scenario before may have left another)
        self.call("P1", "set-sun", sun=2000)
        self.clear_zombies()
        check(self.play("P2").get("friendHooksOk") is True, "every friend-play hook attached on P2")
        present = {}
        for c in COPIES:
            t = self.tools(c)
            self.keys[c] = {k: v for k, v in (t.get("keys") or {}).items() if isinstance(v, int) and v > 0}
            say(f"      {c} hotkeys: {t.get('keys')}; slow-key handlers {t.get('slowHandlers')}")
            say(f"      {c} tools: " + json.dumps({k: {kk: v.get(kk) for kk in ('present', 'active', 'inSlot', 'x', 'y', 'slotX', 'slotY', 'cd', 'fullCd', 'coolSpeed', 'available')} for k, v in (t.get('tools') or {}).items()}))
            present[c] = set()
            for name, v in (t.get("tools") or {}).items():
                if v.get("present") and v.get("active"):
                    present[c].add(name)
                    if v.get("inSlot") and "slotX" in v and (abs(v["slotX"] - v["x"]) > 0.05 or abs(v["slotY"] - v["y"]) > 0.05):
                        say(f"      note: {c}'s {name} sits in its slot at {v['x']},{v['y']} but its slot object is at {v['slotX']},{v['slotY']} (the tool's own position is clicked)")
        for name in TRACE_KEYS:
            check(all(name in present[c] for c in COPIES),
                  f"setup: the {name} slot is on both copies in level {self.level_type}/{self.level_no} (P1 {sorted(present['P1'])}, P2 {sorted(present['P2'])}); "
                  "a wrong level or tools not unlocked in the test save: use --level N or progress-set")
        self.dump("start")
        self.soft("shots", lambda: self.shots("start"))
        check(self.soft("P2's Peashooter card", lambda: self.card("P2", PEASHOOTER)) is not None, "setup: P2 has its Peashooter card in its bank")
        # P2's own plant for the shovel: through its card, as play_2p (a request the host answers Ok).
        try:
            self.request(PEASHOOTER, P2_OWN[0], P2_OWN[1], "Ok")
        except Exception as e:  # noqa: BLE001 - the shovel step then records a setup note and is skipped
            self.setup_lost(f"P2 could not plant its own Peashooter at {P2_OWN} with its card ({e})")

        parts = [(3, "Shovel", self.shovel), (4, "Glove", self.glove), (5, "Hammer", self.hammer), (6, "Wheel", self.wheel), (7, "slow mode", self.slow)]
        try:
            for n, name, fn in parts:
                self.step(n)
                self.part(name.lower(), fn)
                self.call("P1", "set-sun", sun=2000)
        except SetupError as e:
            self.setup_lost(f"the tool steps stopped: {e}")

        self.step(8)
        h, f = (self.level("P1").get("mirror") or {}), (self.level("P2").get("mirror") or {})
        self.expect(not f.get("mismatchesSent") and not h.get("hostMismatches") and not f.get("failedCreates"),
                    f"no sync mismatch ({f.get('mismatchesSent')}/{h.get('hostMismatches')}/{f.get('failedCreates')})")
        p2 = self.play("P2")
        say(f"      P2: sent {p2.get('requestsSent')}, replies {p2.get('replies')}, refused here {p2.get('refusedHere')}")
        say(f"      host handled: {self.play('P1').get('handled')}")
        self.dump("end")
        with open(os.path.join(self.out, "tool-failures.json"), "w", encoding="utf-8") as fh:
            json.dump({"failures": self.failures, "setup": self.setup_notes, "unobservable": self.unobservable}, fh, indent=1)
        with open(os.path.join(self.out, "tool-traces.json"), "w", encoding="utf-8") as fh:
            json.dump(self.traces, fh)
        self.soft("to menu", self.to_menu_both)
        self.assert_isolated(COPIES)
        self.mark("tools 2p finished")
        say()
        for u in self.unobservable:
            say(f"  NOT OBSERVED: {u}")
        for u in self.setup_notes:
            say(f"  SETUP (not a tool bug): {u}")
        if self.failures:
            say(f"  {len(self.failures)} tool check(s) failed:")
            for x in self.failures:
                say(f"    - {x}")
            raise Failure(f"{len(self.failures)} tool check(s) failed (listed above and in tool-failures.json)")
        if self.setup_notes:
            raise Failure(f"no tool check failed, but {len(self.setup_notes)} setup problem(s) left parts unjudged (listed above)")
        say("  every tool check passed")


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser(description="A guest's in-level tools and per-player cooldowns (2 real copies).")
    ap.add_argument("--level", type=int, default=2, help="level number (default 2)")
    ap.add_argument("--type", type=int, default=0, help="level type for enter-level (0 adventure, default)")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--out-dir")
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.abspath(args.out_dir or os.path.join(base.ROOT, "scenario-runs", "tools2p-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S")))
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if os.path.exists(base.DIRTY_FLAG):
        say(f"REFUSED: {base.DIRTY_FLAG} exists; run launch.ps1 -Kill and owner-save.ps1 -Compare first.")
        return 2
    os.makedirs(out_dir, exist_ok=True)
    handlers = {s: signal.signal(s, base._interrupt) for s in base._signals()}
    finished, clean, logs_before = False, False, None
    with open(os.path.join(out_dir, "scenario.log"), "a", encoding="utf-8") as log:
        base._log_file = log
        try:
            say(f"output folder: {out_dir}")
            code, _ = base.run_tool(base.pwsh(base.OWNER_SAVE, "-Snapshot"), 120, "owner-snapshot", out_dir)
            if code != 0:
                raise Failure(f"owner-save.ps1 -Snapshot failed (exit {code}); nothing was launched")
            logs_before = mir.util.snapshot_logs(base.ROOT, COPIES)
            Tools(out_dir, args.level, args.type).run(args.min_free_gb, args.allow_others)
            finished = True
        except KeyboardInterrupt:
            say("INTERRUPTED")
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("TOOLS RUN PASSED" if finished and clean else "TOOLS RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
