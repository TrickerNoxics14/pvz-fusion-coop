"""The co-op card screen (owner 2026-12-09): no library page holds more than the game's 54 cards (the rest are on later
  pages, shown by the game's Previous / Next), and FusionMP's "Waiting for X to be ready." line covers none of the
  right-side buttons (Basic Plants, Unique Plants, CustomizeLib's 二创植物, Save Loadout, Previous / Next). Both copies,
  every library tab, with screenshots.

  py -I tools/bot/scenarios/chooser_pages_2p.py [--type T] [--level N] [--allow-others] [--min-free-gb N]

  Default: Adventure level 2. PvZ_Fusion+ leaves CustomizeLib's extra Basic cards on page 1 in its limited-challenge
  selections (board type 1, level 192, evolution war); try one of those (e.g. --type 1 --level N) to see the move made.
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
STEPS = {1: "launch", 2: "co-op card screen", 3: "library tabs on both copies", 4: "P2 ready: its waiting line", 5: "leave"}
TABS = [("normal", "basic"), ("color", "unique"), ("custom", "custom-2chuang")]
PER_PAGE = 54
SETTLE_S = 1.6   # the page pass waits for one unchanged read (0.5 s apart); the waiting line moves within 0.2 s


class Chooser(play.Play):
    def step(self, n):
        say(); say(f"--- step {n}: {STEPS[n]}"); self.mark(f"step {n}: {STEPS[n]}")

    def look(self, c, label, want_text):
        got = self.call(c, "chooser")
        with open(os.path.join(self.out, f"chooser-{label}-{c}.json"), "w", encoding="utf-8") as f:
            json.dump(got, f, indent=1, ensure_ascii=False)
        check(got.get("libraryFound"), f"{c}: the seed library is there")
        for cont in got.get("containers") or []:
            if not cont.get("present"):
                continue
            shown = [p["shown"] for p in cont.get("pages") or []]
            say(f"      {c} {cont['name']}: shown per page {shown}")
            check(all(n <= PER_PAGE for n in shown), f"{c} {cont['name']}: no page over {PER_PAGE} ({shown})")
            if cont["name"] == "CustomCards":
                # CustomizeLib's page copy carried 19 Unique Plants cards onto page 2 (2026-12-09).
                strays = [p.get("gamePlants") for p in cont.get("pages") or []]
                check(not any(strays), f"{c} CustomCards: only custom plants on its pages (game plants per page {strays})")
            if cont.get("active"):
                # Owner 2026-12-09: CustomizeLib's 二创植物 pages were all on at once, drawn over each other.
                on = [p["index"] + 1 for p in cont.get("pages") or [] if p.get("active")]
                check(len(on) == 1, f"{c} {cont['name']}: one page shown at a time (shown: {on})")
        for line in got.get("pagesReport") or []:
            say(f"      {c} page pass: {line}")
        w = got.get("waiting") or {}
        say(f"      {c} waiting line {w.get('rect')} '{w.get('text')}'")
        check(w.get("rect") is not None, f"{c}: the waiting line is on the card screen")
        if want_text:
            check(bool((w.get("text") or "").strip()), f"{c}: the waiting line has text")
        for b in got.get("buttons") or []:
            say(f"      {c} button {b['path']} '{b.get('text')}' {b['rect']}")
        check(not got.get("overlaps"), f"{c}: the waiting line and teammate rows cover no button ({got.get('overlaps')})")
        return got

    def run(self, level_type, level_number, min_free_gb, allow_others):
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
        info = self.call("P1", "enter-level", type=level_type, number=level_number, timeout_s=60)
        check(info.get("status") == "Selecting", f"P1 is on the card screen ({info.get('status')})")
        self.wait_level("P2 on the card screen", "P2", lambda v: v.get("onCardScreen") and v.get("phase") == "Picking", 60)
        time.sleep(SETTLE_S)

        self.step(3)
        for tab, label in TABS:
            opened = {}
            for c in COPIES:
                try:
                    opened[c] = self.call(c, "library-tab", tab=tab)
                except Exception as e:  # noqa: BLE001
                    if tab == "custom":
                        say(f"      {c}: no 二创植物 tab ({e}); skipped")
                        continue
                    raise
            if not opened:
                continue
            time.sleep(SETTLE_S)
            for c in opened:
                say(f"      {c} shows {opened[c]}")
                self.look(c, label, want_text=(c == "P1"))
            self.soft("shot", lambda: self.shots(label))
            # Later pages of this tab, through the game's own Next button, then back.
            pages = {}
            for c in opened:
                got = self.call(c, "chooser")
                cont = next((k for k in got.get("containers") or [] if k.get("name") == opened[c].get("shown")), None)
                pages[c] = len((cont or {}).get("pages") or [])
            for n in range(1, max(pages.values() or [1])):
                for c in opened:
                    if n < pages[c]:
                        say(f"      {c} next page: {self.call(c, 'library-tab', page='next')}")
                        got = self.call(c, "chooser")
                        cont = next((k for k in got.get("containers") or [] if k.get("name") == opened[c].get("shown")), None)
                        on = [p["index"] + 1 for p in (cont or {}).get("pages") or [] if p.get("active")]
                        check(bool(cont and cont.get("active")), f"{c} {opened[c].get('shown')}: the tab stays shown after Next")
                        check(on == [n + 1], f"{c} {opened[c].get('shown')}: Next shows page {n + 1} alone (shown: {on})")
                self.soft("shot", lambda: self.shots(f"{label}-page{n + 1}"))
            for n in range(1, max(pages.values() or [1])):
                for c in opened:
                    if n < pages[c]:
                        self.call(c, "library-tab", page="last")

        self.step(4)
        self.call("P2", "library-tab", tab="normal")
        self.call("P2", "start")   # P2 ready: nobody left to name, the line empties
        self.wait_level("P1 sees P2 ready", "P1", lambda v: any(p["id"] == 1 and p["ready"] for p in v.get("players") or []), 8)
        time.sleep(SETTLE_S)
        for c in COPIES:
            # The line names friends not ready yet (HostLevel.WaitText); with P2 ready it is empty on both.
            self.look(c, "ready", want_text=False)
        self.soft("shot", lambda: self.shots("p2-ready"))

        self.step(5)
        self.call("P2", "leave")
        self.soft("to menu", lambda: self.call("P1", "to-menu"))
        self.assert_isolated(COPIES)


def main(argv=None):
    os.environ.setdefault("FUSIONMP_NOPROBE", "1")
    ap = argparse.ArgumentParser()
    ap.add_argument("--type", type=int, default=0, help="level type (0 = Adventure)")
    ap.add_argument("--level", type=int, default=2, help="level number")
    ap.add_argument("--min-free-gb", type=float)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    out_dir = os.path.join(base.ROOT, "scenario-runs", "chooser-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Chooser(out_dir).run(args.type, args.level, args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("CHOOSER RUN PASSED" if finished and clean else "CHOOSER RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
