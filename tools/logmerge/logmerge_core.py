"""Merge FusionMP .jsonl session logs from several players into one timeline.

Usage: logmerge.py a.jsonl b.jsonl ... [-o merged.txt] [--around N]

Ordering: by host time `ht`. Ties break by file order (command line), then line order.
Entries with ht < 0 (host time unknown) are placed using their local time `t`:
  * converted through the nearest following entry of the same file that has ht >= 0
    (est = that_ht - (that_t - t));
  * if none follows, through the nearest preceding one (est = prev_ht + (t - prev_t));
  * if the file has no entry with ht >= 0 at all, the offset between local time and host
    time is taken from the other files (median of t - ht over their entries) and
    est = t - offset; if no file has any ht, plain local time relative to the earliest entry.
Estimated entries are printed as `~<est>` in the ht column.

Output lines (ht with one decimal, like the .log): `ht | p | cat | lvl | msg` (UTF-8), one line per entry: a line
break inside a message is printed as a backslash followed by n.
`p` is the player name plus `#<instance tag>` (the entry's `i`), so two games under one name stay apart and a renamed
player stays recognisable. Entries without a tag (older logs) whose name comes from different log folders are labelled
`p#<copy folder, else a number>`.
A `>>> FIRST DESYNC <<<` marker is put before
the first entry with cat == SYNC and lvl Warn/Error. --around N also prints the N entries
before and after the marker, from every player, to stdout (with the source file).
Unparseable lines are skipped and counted ("skipped N bad lines in <file>" on stderr).
Exit code: 0, or 2 when a desync was found.
"""
import argparse
import json
import os
import re
import statistics
import sys
from datetime import datetime

MARKER = ">>> FIRST DESYNC <<<"


def _ms(t):
    return datetime.fromisoformat(t).timestamp() * 1000.0


def _player_from_name(path):
    parts = os.path.basename(path).rsplit(".", 1)[0].split("_")
    return parts[1] if len(parts) >= 3 else (parts[1] if len(parts) == 2 else "?")


def load(path):
    """Returns (entries, bad_count). Entry: dict with t_ms, ht (int), p, i, cat, lvl, msg."""
    out, bad = [], 0
    player = _player_from_name(path)
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                o = json.loads(line)
                if not isinstance(o, dict):
                    raise ValueError
                ht = o.get("ht", -1)
                out.append({
                    "t_ms": _ms(o["t"]),
                    "ht": float(ht) if isinstance(ht, (int, float)) and not isinstance(ht, bool) else -1.0,
                    "p": str(o.get("p") or player),
                    "i": str(o.get("i") or ""),
                    "dir": os.path.dirname(os.path.abspath(path)),
                    "cat": str(o.get("cat", "")),
                    "lvl": str(o.get("lvl", "")),
                    "msg": str(o.get("msg", "")),
                    "file": os.path.basename(path),
                })
            except (ValueError, KeyError, TypeError):
                bad += 1
    return out, bad


def _estimate(files):
    known = [e for es in files for e in es if e["ht"] >= 0]
    offset = statistics.median(e["t_ms"] - e["ht"] for e in known) if known else None
    base = min((e["t_ms"] for es in files for e in es), default=0.0)
    for es in files:
        n = len(es)
        nxt = [None] * n  # nearest following entry with ht >= 0
        last = None
        for i in range(n - 1, -1, -1):
            nxt[i] = last
            if es[i]["ht"] >= 0:
                last = es[i]
        prv = None  # nearest preceding entry with ht >= 0
        floor = None  # sort time of the previous entry (logs are written in time order)
        for i, e in enumerate(es):
            if e["ht"] >= 0:
                e["est"], e["guess"] = e["ht"], False
            else:
                e["guess"] = True
                if nxt[i] is not None:
                    e["est"] = nxt[i]["ht"] - (nxt[i]["t_ms"] - e["t_ms"])
                elif prv is not None:
                    e["est"] = prv["ht"] + (e["t_ms"] - prv["t_ms"])
                elif offset is not None:
                    e["est"] = e["t_ms"] - offset
                else:
                    e["est"] = e["t_ms"] - base
                if floor is not None and e["est"] < floor:
                    e["est"] = floor
            if e["ht"] >= 0:
                prv = e
            floor = e["est"] if floor is None else max(floor, e["est"])


def _copy_folder(folder):
    """P1..P4 when the log folder belongs to a test copy, else None."""
    for part in reversed(os.path.normpath(folder).split(os.sep)):
        if re.fullmatch(r"P[1-4]", part, re.IGNORECASE):
            return part
    return None


def _label(files):
    """Sets e["who"]: the player name plus whatever tells two games with that name apart."""
    folders = {}  # untagged name -> its log folders, in command line order
    for es in files:
        for e in es:
            if not e["i"] and e["dir"] not in folders.setdefault(e["p"], []):
                folders[e["p"]].append(e["dir"])
    names = {}
    for player, dirs in folders.items():
        if len(dirs) < 2:
            continue
        found = [_copy_folder(d) for d in dirs]
        if None in found or len(set(found)) != len(found):
            found = [str(n + 1) for n in range(len(dirs))]
        names.update({(player, d): name for d, name in zip(dirs, found)})
    for es in files:
        for e in es:
            if e["i"]:
                e["who"] = f"{e['p']}#{e['i']}"
            elif (e["p"], e["dir"]) in names:
                e["who"] = f"{e['p']}#{names[(e['p'], e['dir'])]}"
            else:
                e["who"] = e["p"]


def _one_line(text):
    return "\\n".join(text.splitlines())


def fmt(e):
    ht = ("~%.1f" % e["est"]) if e["guess"] else "%.1f" % e["ht"]
    return f"{ht} | {_one_line(e['who'])} | {e['cat']} | {e['lvl']} | {_one_line(e['msg'])}"


def main(argv=None):
    ap = argparse.ArgumentParser(description="Merge FusionMP jsonl logs by host time.")
    ap.add_argument("files", nargs="+")
    ap.add_argument("-o", "--output")
    ap.add_argument("--around", type=int, default=0, metavar="N")
    args = ap.parse_args(argv)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    if hasattr(sys.stderr, "reconfigure"):
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")

    files = []
    for path in args.files:
        es, bad = load(path)
        if bad:
            print(f"skipped {bad} bad lines in {path}", file=sys.stderr)
        files.append(es)
    _estimate(files)
    _label(files)

    merged = [(e["est"], fi, li, e) for fi, es in enumerate(files) for li, e in enumerate(es)]
    merged.sort(key=lambda x: x[:3])
    entries = [m[3] for m in merged]

    first = next((i for i, e in enumerate(entries)
                  if e["cat"] == "SYNC" and e["lvl"] in ("Warn", "Error")), None)

    lines = []
    for i, e in enumerate(entries):
        if i == first:
            lines.append(MARKER)
        lines.append(fmt(e))
    text = "\n".join(lines) + ("\n" if lines else "")
    if args.output:
        with open(args.output, "w", encoding="utf-8", newline="\n") as f:
            f.write(text)
    else:
        sys.stdout.write(text)

    if first is not None and args.around > 0:
        lo, hi = max(0, first - args.around), min(len(entries), first + args.around + 1)
        print(f"--- around first desync (+-{args.around}) ---")
        for i in range(lo, hi):
            if i == first:
                print(MARKER)
            print(f"[{entries[i]['file']}] {fmt(entries[i])}")
    return 2 if first is not None else 0


if __name__ == "__main__":
    sys.exit(main())
