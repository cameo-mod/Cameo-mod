#!/usr/bin/env python3
"""PLAYTEST-READOUT-01: read-only summary of one DEV playtest game's log folder.

Usage:  python readout_01.py LOG_FOLDER [--tick-ms MS]

Reads every cameo-bot-decision*.jsonl under LOG_FOLDER and every .log/.txt there
for [LOG-IO-DROP] / [LOG-IO-END] / [LOG-IO-FLUSH-TIMEOUT] lines. Writes nothing.
Stdlib only. Anything this build does not write is printed as "not present in this build".

Row facts used (checked against source in the mod worktree; line numbers drift, names do not):
  slow        t, module, us, seat          ModularBot.SlowRow.cs: written at >= 2000 us.
                                           This tool keeps only t > 10 and us >= 5000.
  slow_cap    cap, small_cap, big_cap,     per-window caps (16 small + 16 big per 300 ticks),
              window_ticks                 so per-module counts are LOWER BOUNDS.
  gap         module, refused_batches,     BotDecisionLogSinkDev.cs (module is "decision_log").
              refused_lines
  end         refused_batches, refused_lines   per flush (the last run only). Whole-game
              refused_batches_total, refused_lines_total, queue_dropped, queue_failed,
              queue_peak_pending on the same row (BotDecisionLogSinkDev.cs:152-161, master fef4cb229).
  frame       sim_sum_ms, win_ticks       FrameProbeDev.cs (one row per 300 ticks).
  crawl       decision / order values starting crawl_: decision rows from CrawlDecisionLog.cs
              (crawl_pick, crawl_search_yield, crawl_no_forward_cell, crawl_link_probe, crawl_hold,
              crawl_link_claim_refused, crawl_link_wait) and order rows (crawl_place).
  expansion   ExpansionPlannerBotModule.DecisionLog.cs state rows (keys refinery_wanted,
              wanted_prerequisite, anchors); decision rows carry a decision value.
  refinery    refinery_wanted (expansion state rows), refinery_cap (HarvesterBotModuleCA.cs:518).
  Keys named expansion_*, crawl_*, refinery_* are also counted generically, but none is written
  as a key prefix today: the crawl_* names in the source are ablation IDs (AblationIds.*).
Engineer rows (eng_capture_summary / _class / _result) are not written by this build;
they are reported as absent. Their field names are unknown, so the tool does not parse
captures by half, owner or value.
"""

import argparse
import json
import os
import re
import sys

EARLY_TICK = 10
MIN_US = 5000
ENG_KINDS = ("eng_capture_summary", "eng_capture_class", "eng_capture_result")
KEY_PREFIXES = ("expansion_", "crawl_", "refinery_")
DROP_RE = re.compile(r"\[LOG-IO-DROP\] writer=(\S+)")
END_RE = re.compile(r"\[LOG-IO-END\] dropped=(\d+) failed=(\d+)")
TIMEOUT_RE = re.compile(r"\[LOG-IO-FLUSH-TIMEOUT\] unwritten=(\d+) dropped=(\d+)")


def as_int(value, default=0):
    if isinstance(value, bool) or not isinstance(value, int):
        return default
    return value


def find_files(folder, accept):
    found = []
    for root, _dirs, names in os.walk(folder):
        for name in names:
            if accept(name):
                found.append(os.path.join(root, name))
    return sorted(found)


def read_rows(paths):
    rows, bad = [], 0
    for path in paths:
        with open(path, encoding="utf-8", errors="replace") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                try:
                    obj = json.loads(line)
                except ValueError:
                    bad += 1
                    continue
                if isinstance(obj, dict):
                    rows.append(obj)
                else:
                    bad += 1
    return rows, bad


def scan_text_logs(paths):
    drops, ends, timeouts = {}, [], []
    for path in paths:
        with open(path, encoding="utf-8", errors="replace") as handle:
            for line in handle:
                match = DROP_RE.search(line)
                if match:
                    writer = match.group(1)
                    drops[writer] = drops.get(writer, 0) + 1
                    continue
                match = END_RE.search(line)
                if match:
                    ends.append((int(match.group(1)), int(match.group(2))))
                    continue
                match = TIMEOUT_RE.search(line)
                if match:
                    timeouts.append((int(match.group(1)), int(match.group(2))))
    return drops, ends, timeouts


END_TOTAL_KEYS = ("refused_batches_total", "refused_lines_total", "queue_dropped", "queue_failed", "queue_peak_pending")


def end_summary(row):
    """The end row: per-flush refusals (last run only) and, when the build writes them, whole-game totals."""
    if row is None:
        return None
    totals = {k: row[k] for k in END_TOTAL_KEYS if isinstance(row.get(k), int)}
    return {
        "last_flush_batches": as_int(row.get("refused_batches")),
        "last_flush_lines": as_int(row.get("refused_lines")),
        "totals": totals or None,
    }


def summarize(folder, tick_ms=None):
    jsonl = find_files(folder, lambda n: "cameo-bot-decision" in n and n.endswith(".jsonl"))
    text = find_files(folder, lambda n: n.endswith((".log", ".txt")))
    rows, bad = read_rows(jsonl)
    summary = {"jsonl_files": len(jsonl), "rows": len(rows), "bad_lines": bad, "tick_ms": tick_ms}

    # (1) calls >= 5 ms after tick 10, per module
    slow = [r for r in rows if r.get("kind") == "slow"]
    early_excluded = sum(1 for r in slow if as_int(r.get("t")) <= EARLY_TICK)
    hot = [r for r in slow if as_int(r.get("t")) > EARLY_TICK and as_int(r.get("us")) >= MIN_US]
    per_module = {}
    for r in hot:
        module = str(r.get("module") or "?")
        entry = per_module.setdefault(module, {"count": 0, "max_us": 0, "worst_tick": None})
        entry["count"] += 1
        us = as_int(r.get("us"))
        if us > entry["max_us"]:
            entry["max_us"] = us
            entry["worst_tick"] = as_int(r.get("t"))
    summary["calls"] = {
        "slow_rows": len(slow),
        "early_excluded": early_excluded,
        "hot_total": len(hot),
        "per_module": per_module,
        "caps": [{k: r.get(k) for k in ("cap", "small_cap", "big_cap", "window_ticks")}
                 for r in rows if r.get("kind") == "slow_cap"],
    }

    # (2) log loss: decision-log gap/end rows, plus LOG-IO lines in text logs
    gap_refused = 0
    end_row = None
    for r in rows:
        if r.get("kind") == "gap":
            gap_refused += as_int(r.get("refused_batches"))
        elif r.get("kind") == "end":
            end_row = r  # one end row per game; the last one wins
    drops, ends, timeouts = scan_text_logs(text)
    summary["loss"] = {
        "gap_refused_batches": gap_refused,
        "end": end_summary(end_row),
        "drop_by_writer": drops,
        "log_io_end": ends,
        "flush_timeouts": timeouts,
    }

    # (3) engineer capture rows
    engineer = {}
    for kind in ENG_KINDS:
        hits = [r for r in rows if r.get("kind") == kind]
        engineer[kind] = {
            "rows": len(hits),
            "first_tick": min((as_int(r.get("t")) for r in hits), default=None),
        }
    summary["engineer"] = engineer

    # (4) expansion / crawl / refinery keys on any row
    keys = {}
    for r in rows:
        tick = r.get("t") if isinstance(r.get("t"), int) else None
        for key in r:
            if key.startswith(KEY_PREFIXES):
                entry = keys.setdefault(key, {"rows": 0, "first_tick": None})
                entry["rows"] += 1
                if tick is not None and (entry["first_tick"] is None or tick < entry["first_tick"]):
                    entry["first_tick"] = tick
    summary["keys"] = keys

    # (4b) named crawl values (decision / order fields) and expansion state rows
    crawl = {}
    for r in rows:
        tick = r.get("t") if isinstance(r.get("t"), int) else None
        for field in ("decision", "order"):
            value = r.get(field)
            if isinstance(value, str) and value.startswith("crawl_"):
                entry = crawl.setdefault(value, {"rows": 0, "first_tick": None})
                entry["rows"] += 1
                if tick is not None and (entry["first_tick"] is None or tick < entry["first_tick"]):
                    entry["first_tick"] = tick
    summary["crawl"] = crawl
    summary["expansion_state_rows"] = sum(1 for r in rows if "wanted_prerequisite" in r)

    # (5) game length and bot share
    ticks = [r["t"] for r in rows if isinstance(r.get("t"), int)]
    last_tick = max(ticks) if ticks else None
    frame_sim_ms = sum(as_int(r.get("sim_sum_ms")) for r in rows if r.get("kind") == "frame")
    frame_rows = sum(1 for r in rows if r.get("kind") == "frame")
    hot_us = sum(as_int(r.get("us")) for r in hot)
    summary["length"] = {
        "last_tick": last_tick,
        "frame_rows": frame_rows,
        "frame_sim_ms": frame_sim_ms,
        "hot_us": hot_us,
        "bot_share": (hot_us / (frame_sim_ms * 1000.0)) if frame_sim_ms > 0 else None,
    }
    return summary


def render(s):
    out = []
    out.append(f"jsonl files: {s['jsonl_files']}  rows: {s['rows']}  bad lines: {s['bad_lines']}")
    if s["jsonl_files"] == 0:
        out.append("no cameo-bot-decision*.jsonl found: the DEV decision log was not on, or the folder is wrong")

    c = s["calls"]
    out.append(f"(1) calls >= 5 ms after tick 10: {c['hot_total']} (slow rows {c['slow_rows']}, early excluded {c['early_excluded']})")
    if c["per_module"]:
        for module in sorted(c["per_module"]):
            e = c["per_module"][module]
            out.append(f"    {module}: count {e['count']}, max {e['max_us']} us, worst tick {e['worst_tick']}")
    else:
        out.append("    no slow rows >= 5 ms after tick 10")
    if c["caps"]:
        out.append("    LOWER BOUND: slow rows are capped per 300-tick window; caps: " + "; ".join(
            f"cap {x['cap']} small {x['small_cap']} big {x['big_cap']} window {x['window_ticks']}" for x in c["caps"]))

    lo = s["loss"]
    out.append(f"(2) log loss: gap rows refused batches (sum) {lo['gap_refused_batches']}")
    end = lo["end"]
    if end is None:
        out.append("    end row: not present")
    elif end["totals"]:
        t = end["totals"]
        out.append("    whole game (end row): refused batches {}, refused lines {}, queue dropped {}, queue failed {}, peak pending {}".format(
            t.get("refused_batches_total", "n/a"), t.get("refused_lines_total", "n/a"),
            t.get("queue_dropped", "n/a"), t.get("queue_failed", "n/a"), t.get("queue_peak_pending", "n/a")))
    else:
        out.append(f"    end row: last flush refused {end['last_flush_batches']} batches / {end['last_flush_lines']} lines; whole-game totals not present in this build")
    if lo["drop_by_writer"]:
        out.append("    LOG-IO-DROP per channel: " + ", ".join(f"{w} {n}" for w, n in sorted(lo["drop_by_writer"].items())))
    else:
        out.append("    no LOG-IO-DROP lines found")
    if lo["log_io_end"]:
        out.append("    LOG-IO-END (dropped, failed): " + ", ".join(f"({d}, {f})" for d, f in lo["log_io_end"]))
    if lo["flush_timeouts"]:
        out.append("    LOG-IO-FLUSH-TIMEOUT (unwritten, dropped): " + ", ".join(f"({u}, {d})" for u, d in lo["flush_timeouts"]))

    out.append("(3) engineer capture rows:")
    for kind, e in s["engineer"].items():
        if e["rows"] == 0:
            out.append(f"    {kind}: not present in this build")
        else:
            out.append(f"    {kind}: {e['rows']} rows, first tick {e['first_tick']} (fields not parsed)")

    out.append("(4) expansion / crawl / refinery keys:")
    if s["keys"]:
        for key in sorted(s["keys"], key=lambda k: (-s["keys"][k]["rows"], k))[:20]:
            e = s["keys"][key]
            out.append(f"    {key}: rows {e['rows']}, first tick {e['first_tick']}")
    else:
        out.append("    none present")
    if s["crawl"]:
        out.append("    crawl rows: " + ", ".join(
            f"{v} {e['rows']} (first tick {e['first_tick']})" for v, e in sorted(s["crawl"].items())))
    else:
        out.append("    crawl rows: none present")
    out.append(f"    expansion state rows (wanted_prerequisite): {s['expansion_state_rows']}")

    ln = s["length"]
    if ln["last_tick"] is None:
        out.append("(5) game length: no ticks found")
    else:
        if s["tick_ms"]:
            minutes = ln["last_tick"] * s["tick_ms"] / 60000.0
            out.append(f"(5) game length: last tick {ln['last_tick']} = {minutes:.1f} min at {s['tick_ms']} ms/tick")
        else:
            out.append(f"(5) game length: last tick {ln['last_tick']} (pass --tick-ms for minutes; not assumed)")
    if ln["bot_share"] is None:
        out.append(f"    bot share: n/a (frame rows {ln['frame_rows']}, sim_sum_ms {ln['frame_sim_ms']})")
    else:
        out.append(f"    bot share: {ln['bot_share'] * 100:.2f}% of frame sim time in logged >= 5 ms bot calls (LOWER BOUND)")
    return "\n".join(out)


def main(argv=None):
    parser = argparse.ArgumentParser(description="Read-only summary of one DEV playtest log folder.")
    parser.add_argument("folder")
    parser.add_argument("--tick-ms", type=int, default=None, help="ms per world tick, for the minutes line")
    args = parser.parse_args(argv)
    if not os.path.isdir(args.folder):
        print(f"not a folder: {args.folder}", file=sys.stderr)
        return 2
    print(render(summarize(args.folder, args.tick_ms)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
