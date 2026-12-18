"""One copy, solo (no co-op): CustomizeLib's 二创植物 tab on the card screen shows one page at a time, holds only custom plants,
and Previous / Next page through it (owner 2026-12-09: "Yes, solo too"). Screenshots of page 1 and page 2.

  py -I tools/bot/scenarios/chooser_solo.py [--min-free-gb N] [--allow-others]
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
import play_level as pl  # noqa: E402

mir, base, COPIES = pl.mir, pl.base, pl.COPIES
say, check, Failure = base.say, base.check, base.Failure


class Solo(pl.Level):
    def custom(self):
        got = self.call("P1", "chooser")
        return next((k for k in got.get("containers") or [] if k.get("name") == "CustomCards"), None)

    def run(self, min_free_gb, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        self.call("P1", "enter-level", type=0, number=2, timeout_s=60)
        time.sleep(6)
        check(self.call("P1", "chooser").get("libraryFound"), "solo: the seed library is there")
        self.call("P1", "library-tab", tab="custom")
        time.sleep(1.0)
        cont = self.custom()
        check(cont is not None, "solo: the 二创植物 tab is there")
        pages = cont.get("pages") or []
        on = [p["index"] + 1 for p in pages if p.get("active")]
        strays = [p.get("gamePlants") for p in pages]
        say(f"      pages {[(p['index'] + 1, p['children'], p['shown'], p['gamePlants']) for p in pages]}")
        check(on == [1], f"solo: the tab shows page 1 alone (shown: {on})")
        check(not any(strays), f"solo: only custom plants on its pages (game plants per page {strays})")
        shot1 = os.path.join(self.out, "solo-custom-page1.png")
        self.call("P1", "screenshot", path=shot1)
        for n in range(2, len(pages) + 1):
            self.call("P1", "library-tab", page="next")
            time.sleep(0.8)
            cont = self.custom()
            on = [p["index"] + 1 for p in (cont or {}).get("pages") or [] if p.get("active")]
            check(bool(cont and cont.get("active")), f"solo: the tab stays shown after Next")
            check(on == [n], f"solo: Next shows page {n} alone (shown: {on})")
            self.call("P1", "screenshot", path=os.path.join(self.out, f"solo-custom-page{n}.png"))
        self.call("P1", "library-tab", page="last")
        time.sleep(0.8)
        on = [p["index"] + 1 for p in (self.custom() or {}).get("pages") or [] if p.get("active")]
        check(on == [max(1, len(pages) - 1)], f"solo: Previous goes back a page (shown: {on})")
        self.call("P1", "library-tab", tab="normal")
        time.sleep(0.8)
        cont = self.custom()
        check(not (cont or {}).get("active"), "solo: Basic Plants hides the 二创植物 tab")
        say(f"SHOT {shot1}")


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--min-free-gb", type=float, default=0)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "chooser-solo-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Solo(out_dir).run(args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("SOLO CHOOSER RUN PASSED" if finished and clean else "SOLO CHOOSER RUN FAILED")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
