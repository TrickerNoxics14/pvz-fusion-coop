"""One copy at the main menu: writes the pictures of some plants as PNG files (the whole plant on a see-through background,
every sprite it is made of, and a parts list), for artists. Nothing is played or changed.

  py -I tools/bot/scenarios/art_export.py --folder C:\\out [--types 27,12] [--min-free-gb N] [--allow-others]
"""
import argparse
import datetime
import os
import signal
import sys
import traceback

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
sys.path.insert(0, HERE)
import play_level as pl  # noqa: E402

mir, base, COPIES = pl.mir, pl.base, pl.COPIES
say, Failure = base.say, base.Failure


class Export(pl.Level):
    words = ""
    max = 40
    frames = []
    fps = 30

    def export(self, types, folder, min_free_gb, allow_others):
        cmd = base.pwsh(base.LAUNCH, "-Copies", "P1") + (["-MinFreeGB", str(min_free_gb)] if min_free_gb else []) + (["-AllowOthers"] if allow_others else [])
        code, _ = base.run_tool(cmd, base.LAUNCH_TIMEOUT_S, "launch", self.out)
        if code != 0:
            raise Failure(f"launch.ps1 refused or failed (exit {code})")
        self.setup()
        if self.words:
            got = self.call("P1", "find-sprites", words=self.words, folder=os.path.join(folder, "sprites"), max=self.max)
            say(f"FOUND {got['found']} sprites, saved {got['saved']}")
            for s in got["sprites"]:
                say(f"  SPRITE {s.get('sprite')} {s.get('w')}x{s.get('h')} {s.get('file') or s.get('error') or ''}")
        for t in self.frames:
            got = self.call("P1", "export-frames", type=t, folder=os.path.join(folder, f"{t}-frames"), fps=self.fps, timeout_s=300)
            say(f"FRAMES {got}")
        for t in types:
            got = self.call("P1", "export-art", type=t, folder=os.path.join(folder, str(t)))
            say(f"EXPORT {got}")


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--folder", required=True)
    ap.add_argument("--types", default="27,12")
    ap.add_argument("--words", default="", help="also export loaded sprites whose name has one of these words (comma separated)")
    ap.add_argument("--max", type=int, default=40)
    ap.add_argument("--frames", default="", help="plant types whose animations are written frame by frame (comma separated)")
    ap.add_argument("--fps", type=float, default=30)
    ap.add_argument("--min-free-gb", type=float, default=0)
    ap.add_argument("--allow-others", action="store_true")
    args = ap.parse_args(argv)
    COPIES[:] = ["P1"]
    out_dir = os.path.join(base.ROOT, "scenario-runs", "art-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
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
            Export.words, Export.max = args.words, args.max
            Export.frames, Export.fps = [int(x) for x in args.frames.split(",") if x], args.fps
            Export(out_dir).export([int(x) for x in args.types.split(",")], args.folder, args.min_free_gb, args.allow_others)
            finished = True
        except Exception as e:  # noqa: BLE001
            say(f"STOPPED: {e}")
            say(traceback.format_exc())
        finally:
            for s in handlers:
                signal.signal(s, signal.SIG_IGN)
            clean = base.cleanup(logs_before, out_dir)
        say("ART EXPORT FINISHED" if finished and clean else "ART EXPORT STOPPED EARLY")
    return 0 if finished and clean else 1


if __name__ == "__main__":
    sys.exit(main())
