#!/usr/bin/env python3
"""PLAYTEST-READOUT-01: read-only summary of one DEV playtest game's log folder.

Usage:  python readout_01.py LOG_FOLDER [--tick-ms MS]

Reads every cameo-bot-decision*.jsonl under LOG_FOLDER and every .log/.txt there
for [LOG-IO-DROP] / [LOG-IO-END] / [LOG-IO-FLUSH-TIMEOUT] lines. Writes nothing.
Stdlib only. Anything this build does not write is printed as "not present in this build".

Row facts used (checked against source in the mod worktree; line numbers drift, names do not):
  slow        t, module, us, seat          ModularBot.SlowRow.cs: written at >= 2000 us.
                                           This tool keeps only t > 10 and us >= 5000.
  slow_cap    cap, small_cap, big_cap,     per-window caps (small + big per 300 ticks, big from big_us),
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


# ---- M6 verdict (M6-PREP-01 section 4; addendum 01 sections 0, 2, 3 and 4) -----------------------
# Offline and read-only, like the read-out above: it reads log files after the game has closed and
# launches nothing. Rules 2 and 2b read ge5ms_after10 from the mod's BotModuleTiming scope=game rows
# (perf.log) and the one-sided [BOT-MODULE-SPIKE] lines (debug.log). Goals are reported, never gated.
# rc: 0 = gate PASS, 1 = gate FAIL, 2 = invalid run (a precondition or the cross-check failed).

import subprocess

M6_GATE_MS = 5
M6_CROSS_CHECK_MS = 5.1  # one-sided: a raw call under 5 ms cannot print 5.1 or more (addendum rule 2b)
M6_BUCKET = 100
M6_BUCKET_LO, M6_BUCKET_HI = 400, 1300
M6_GOAL_MEAN_MS = 20.0
M6_GOAL_PAUSE_MS = 40.0
M6_GOAL_GROWTH = 1.15
M6_GIT_TIMEOUT_S = 60
# ALLOC-GC batch 1 (sonnet/alloc-gc-01 tip). Gate 6 merges it as a merge commit, so the full SHA stays an ancestor.
M6_BATCH1_SHA = "9088041a57d92132ad16ce09b08b859e051734f6"
# ALLOC-GC batch 0 tip (workhorse/alloc-b0-01): the gc2 writer. A gate merge keeps it as an ancestor of the build.
M6_BATCH0_SHA = "6d23282be11ce0a9bdb48dd37013daf79c1b6783"
FULL_SHA_RE = re.compile(r"[0-9a-f]{40}")
SEGMENT_START = "start window_ticks="

TIMING_RE = re.compile(r"BotModuleTiming .*? seat=(\S+) scope=game module=(\S+) .*?ge5ms_after10=(\d+) .*?go_calls=(\d+)")
MAX_MS_RE = re.compile(r"\bmax_ms=([0-9.]+)")
TICK_RE = re.compile(r"\btick=(\d+)")
SPIKE_RE = re.compile(r"\[BOT-MODULE-SPIKE\]\[WT (\d+)\] seat=([^#\s]+)#\S* module=(\S+) = ([0-9.]+) ms")
WINDOW_RE = re.compile(r"^window n=(\d+) tick_from=(\d+) tick_to=(\d+) world_ticks=(\d+) wall_ms=\S+ "
                       r"world_tick_total_ms=\S+ world_tick_mean_ms=([0-9.]+) world_tick_max_ms=([0-9.]+)")
GC_RE = re.compile(r"^gc gen0=(\d+) gen1=(\d+) gen2=(\d+) pause_ms=([0-9.]+)")
BOT_TICK_RE = re.compile(r"^bot_tick_agg ticks=\d+ overflow_ticks=\d+ max_us=\d+ p50_us_le=(\d+) p95_us_le=(\d+) p99_us_le=(\d+)")


def m6_lines(path):
    with open(path, encoding="utf-8", errors="replace") as handle:
        return handle.read().splitlines()


def m6_segments(lines):
    """One segment per game in a sim_agg.log. Each game opens with a `start window_ticks=` line
    (SimAggregator, world load). A log with no start line counts as one segment."""
    starts = [i for i, line in enumerate(lines) if line.startswith(SEGMENT_START)]
    if not starts:
        return [lines]
    ends = starts[1:] + [len(lines)]
    return [lines[s:e] for s, e in zip(starts, ends)]


def m6_segment_info(seg):
    """Players, map cells and the largest actor count of one segment, from its scale lines."""
    info = {"players": None, "map_cells": None, "max_actors": None}
    for line in seg:
        if not line.startswith("scale "):
            continue
        fields = {k: int(v) for k, v in re.findall(r"(\w+)=(-?\d+)", line)}
        if info["players"] is None and "players" in fields:
            info["players"] = fields["players"]
        if info["map_cells"] is None and "map_cells" in fields:
            info["map_cells"] = fields["map_cells"]
        if "actors" in fields:
            info["max_actors"] = max(info["max_actors"] or 0, fields["actors"])
    return info


def m6_pick(segments, game):
    """(segment, error). More than one game needs --game K (1-based). A bad K is an error, never a silent pick."""
    if game is None:
        if len(segments) > 1:
            return None, f"sim_agg.log has {len(segments)} games; pass --game K (1-{len(segments)})"
        return segments[0], None
    if not 1 <= game <= len(segments):
        return None, f"--game {game} is out of range (the log has {len(segments)} game(s))"
    return segments[game - 1], None


def m6_perf_runs(lines):
    """Runs of scope=game rows. A new run starts when a (seat, module) key repeats, or when the tick changes.
    All seats of one game flush in one GameOver loop at one WorldTick, so a tick change marks the next game
    (the next game can end later as well as earlier). Rows are sorted heaviest-first per seat, not by game.
    A false split only raises the run count, which fails the one-game-per-launch precondition (rc 2)."""
    runs, cur, keys, last_tick = [], [], set(), None
    for line in lines:
        if "BotModuleTiming" not in line or " scope=game " not in line:
            continue
        m = TIMING_RE.search(line)
        if m is None:
            continue
        key = (m.group(1), m.group(2))
        t = TICK_RE.search(line)
        tick = int(t.group(1)) if t else None
        reset = tick is not None and last_tick is not None and tick != last_tick
        if key in keys or reset:
            runs.append(cur)
            cur, keys = [], set()
        cur.append(line)
        keys.add(key)
        if tick is not None:
            last_tick = tick
    if cur:
        runs.append(cur)
    return runs


def m6_timing(lines):
    """(seat, module) -> {after10, go, max_ms} from the scope=game rows; and the number of duplicate rows."""
    rows, dups = {}, 0
    for line in lines:
        if "BotModuleTiming" not in line or " scope=game " not in line:
            continue
        m = TIMING_RE.search(line)
        if m is None:
            continue
        key = (m.group(1), m.group(2))
        if key in rows:
            dups += 1
            continue
        mx = MAX_MS_RE.search(line)
        rows[key] = {"after10": int(m.group(3)), "go": int(m.group(4)),
                     "max_ms": float(mx.group(1)) if mx else 0.0}
    return rows, dups


def m6_spikes(lines):
    """(seat, module) -> number of spike lines after tick 10 at or above the one-sided threshold."""
    counts = {}
    for line in lines:
        if "[BOT-MODULE-SPIKE]" not in line:
            continue
        m = SPIKE_RE.search(line)
        if m is None or int(m.group(1)) <= EARLY_TICK or float(m.group(4)) < M6_CROSS_CHECK_MS:
            continue
        key = (m.group(2), m.group(3))
        counts[key] = counts.get(key, 0) + 1
    return counts


def m6_blocks(lines):
    """One dict per sim_agg window: tick count, mean/max world tick, whether a gc line came with it,
    gen2 count and pause, scale actors and bot_tick_agg."""
    blocks, cur = [], None
    for line in lines:
        m = WINDOW_RE.match(line)
        if m:
            cur = {"n": int(m.group(1)), "ticks": int(m.group(4)), "mean": float(m.group(5)),
                   "max": float(m.group(6)), "gc": False, "gen2": 0, "pause_ms": 0.0,
                   "actors": None, "bot": None}
            blocks.append(cur)
            continue
        if cur is None:
            continue
        g = GC_RE.match(line)
        if g:
            cur["gc"], cur["gen2"], cur["pause_ms"] = True, int(g.group(3)), float(g.group(4))
        elif line.startswith("scale "):
            fields = {k: int(v) for k, v in re.findall(r"(\w+)=(-?\d+)", line)}
            cur["actors"] = fields.get("actors")
        else:
            b = BOT_TICK_RE.match(line)
            if b:
                cur["bot"] = tuple(int(x) for x in b.groups())
    return blocks


def m6_weighted(pairs):
    total = sum(t for _, t in pairs)
    return (sum(v * t for v, t in pairs) / total) if total else None


def m6_buckets(kept, before=None):
    """Mean world tick per 100-actor bucket (400-1300), weighted by ticks. Compared with BEFORE when given."""
    acc = {}
    for b in kept:
        if b["actors"] is None or b["ticks"] <= 0:
            continue
        key = (b["actors"] // M6_BUCKET) * M6_BUCKET
        if M6_BUCKET_LO <= key <= M6_BUCKET_HI:
            acc.setdefault(key, []).append((b["mean"], b["ticks"]))
    out = {}
    for key in sorted(acc):
        mean = m6_weighted(acc[key])
        entry = {"mean_ms": mean, "ticks": sum(t for _, t in acc[key])}
        if before and str(key) in before.get("buckets", {}):
            base = before["buckets"][str(key)]
            entry["before_ms"] = base
            entry["delta_ms"] = (mean - base) if mean is not None and base is not None else None
        out[str(key)] = entry
    return out


def m6_required(build):
    """The one list of commits a valid M6 build must contain. Every entry is a full SHA checked by ancestry."""
    return [("gap31_port", (build or {}).get("port_sha")), ("alloc_batch0", M6_BATCH0_SHA),
            ("alloc_batch1", M6_BATCH1_SHA)]


def m6_check_required(build):
    """Problems with the build record (empty list = the record proves every required commit).
    Needs the repo for read-only git ancestry and a full 40-hex build_mod_commit."""
    if not build:
        return ["no build record"]
    problems = []
    if build.get("alloc_b1_present") is not True:
        problems.append("alloc_b1_present is not recorded as true")
    repo, mod = build.get("repo"), build.get("build_mod_commit")
    if not repo:
        problems.append("build record lacks repo (read-only git cannot check the required commits)")
        return problems
    if not mod or not FULL_SHA_RE.fullmatch(mod):
        problems.append("build record lacks a full 40-hex build_mod_commit")
        return problems
    for name, sha in m6_required(build):
        if not sha or not FULL_SHA_RE.fullmatch(sha):
            problems.append(f"{name}: no full 40-hex commit in the build record")
            continue
        try:
            proc = subprocess.run(["git", "-C", repo, "merge-base", "--is-ancestor", sha, mod],
                                  capture_output=True, text=True, timeout=M6_GIT_TIMEOUT_S,
                                  creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        except (OSError, subprocess.SubprocessError) as exc:
            problems.append(f"{name}: git could not run ({exc})")
            continue
        if proc.returncode == 1:
            problems.append(f"{name}: {sha[:9]} is not an ancestor of build {mod[:9]}")
        elif proc.returncode != 0:
            problems.append(f"{name}: git merge-base failed (exit {proc.returncode}): {proc.stderr.strip()}")
    return problems


def gc_int(row, key):
    """An int count, or None. A float (NaN, Infinity, 1.5), a bool, a string and a missing key are all None."""
    value = row.get(key)
    if isinstance(value, bool) or not isinstance(value, int):
        return None
    return value


def gc_pause_us(row, key):
    """An int pause in microseconds, or None. A float (NaN, Infinity, 1.5), a bool, a string and a missing key are all None,
    so a bad row can never read as 0 ms."""
    value = row.get(key)
    if isinstance(value, bool) or not isinstance(value, int):
        return None
    return value


def m6_gen2_goal(gc2_rows, kept, writer_proof=False):
    """The gen2 pause goal.
    gc2_rows = batch 0 gc2 rows from --decision-jsonl (None or [] = none given). A matched row has gc_kind
    (not 'unmatched') and gc_pause1_us / gc_pause2_us. An unmatched row has `missing`, the gen2 count the
    record lost. With no gc2 rows the window fallback is used: pause_ms in sim_agg is the total of ALL
    generations, so only windows with gen2 > 0 count, and the value is an upper bound."""
    goal = "gen2 pause < 40 ms"
    if gc2_rows:
        matched = [r for r in gc2_rows if r.get("gc_kind") != "unmatched"]
        unmatched_rows = [r for r in gc2_rows if r.get("gc_kind") == "unmatched"]
        # an unmatched row is itself a lost gen2: count at least 1, and count a non-int `missing` as a bad row
        unmatched = sum(max(gc_int(r, "missing") or 0, 1) for r in unmatched_rows)
        bad_unmatched = sum(1 for r in unmatched_rows if gc_int(r, "missing") is None)
        # The gc2 writer (EmitGen2) always emits both pauses as ints (FrameProbeDev.cs:363-364, 0 when absent). A matched row without
        # two int pauses is unreadable: counted in bad_rows, never read as 0 ms.
        good = [r for r in matched if gc_pause_us(r, "gc_pause1_us") is not None
                and gc_pause_us(r, "gc_pause2_us") is not None]
        bad = len(matched) - len(good)
        pauses = [max(gc_pause_us(r, "gc_pause1_us"), gc_pause_us(r, "gc_pause2_us")) for r in good]
        value = (max(pauses) / 1000.0) if pauses else None
        if value is not None and value >= M6_GOAL_PAUSE_MS:
            met = False
        elif unmatched or bad or value is None:
            met = None
        else:
            met = True
        note = f"batch 0 gc2 rows: {len(matched)} matched, {unmatched} unmatched gen2, {bad} unreadable"
        if unmatched:
            note += "; unmatched gen2 present, so no clean met"
        return {"goal": goal, "value": value, "met": met, "source": "gc2 rows", "unmatched": unmatched,
                "bad_rows": bad + bad_unmatched, "note": note}
    if writer_proof:
        # batch 0 writer ran (gc_config row present) and no gc2 row exists: zero gen2 collections in this game
        return {"goal": goal, "value": 0.0, "met": True, "source": "gc_config proof", "unmatched": 0,
                "note": "batch 0 writer proven by gc_config; zero gen2 collections in the game"}
    if not any(b["gc"] for b in kept):
        return {"goal": goal, "value": None, "met": None, "source": "none", "unmatched": 0,
                "note": "no gc2 rows and no gc lines in the windows: not measurable"}
    gen2_windows = [b for b in kept if b["gen2"] > 0]
    if not gen2_windows:
        return {"goal": goal, "value": 0.0, "met": True, "source": "window fallback", "unmatched": 0,
                "note": "no gen2 collection in any window (no gc2 rows given)"}
    value = max(b["pause_ms"] for b in gen2_windows)
    return {"goal": goal, "value": value, "met": value < M6_GOAL_PAUSE_MS, "source": "window fallback",
            "unmatched": 0, "note": "window upper bound: max pause_ms over windows with gen2 > 0 "
                                    "(pause_ms counts all generations; no gc2 rows)"}


def m6_verdict(perf_lines, debug_lines, sim_lines, build, drops, min_actors=None, expected_bots=None,
               before=None, gc2_rows=None, structure=None, info=None, allow_window_gen2=False,
               writer_proof=False, segment_started=True):
    """structure = (scope=game runs in perf.log, games in sim_agg.log). The one-game-per-launch precondition.
    The gate needs batch 0 gc2 rows: without them the run is invalid (rc 2). The window fallback is for
    non-gate reads only (allow_window_gen2 = --allow-window-gen2)."""
    pre = []
    if not build or build.get("dev") is not True:
        pre.append("build record missing, or dev is not true (a DEV build is required)")
    pre += m6_check_required(build)
    gc2_present = bool(gc2_rows)
    if not allow_window_gen2:
        if not writer_proof:
            pre.append("no gc_config row in --decision-jsonl (batch 0 writer proof): the gen2 pause goal cannot be "
                       "read; this build cannot be gated")
        if not segment_started:
            pre.append("chosen game has no start line in sim_agg.log: the game segment boundary is not proven")
    if structure is not None and structure[0] != structure[1]:
        pre.append(f"perf.log has {structure[0]} scope=game run(s) but sim_agg.log has {structure[1]} game(s): "
                   "one game per launch")
    rows, dups = m6_timing(perf_lines)
    seats = {seat for seat, _ in rows}
    if dups:
        pre.append(f"{dups} duplicate scope=game timing row(s)")
    if not rows:
        pre.append("no scope=game BotModuleTiming rows: the game did not end through the normal path")
    if expected_bots is not None and len(seats) < expected_bots:
        pre.append(f"scope=game timing for {len(seats)} bot seats, expected {expected_bots}")
    spikes = m6_spikes(debug_lines)
    orphans = sorted({seat for seat, _ in spikes if seat not in seats})
    if orphans:
        pre.append("spike lines for seats with no scope=game block: " + ", ".join(orphans))
    kept = [b for b in m6_blocks(sim_lines) if b["n"] != 1]  # window 1 has a stale tick_from
    if not kept:
        pre.append("no sim_agg windows left after dropping window 1")
    actors = [b["actors"] for b in kept if b["actors"] is not None]
    actors_max = max(actors) if actors else None
    if min_actors is not None and (actors_max is None or actors_max < min_actors):
        pre.append(f"max actors {actors_max} below the minimum {min_actors} (run void)")

    # Rule 2: the gate. Log drops do not touch it (addendum rule 3.4).
    total = sum(v["after10"] for v in rows.values())
    nonzero = [{"seat": s, "module": m, "ge5ms_after10": v["after10"], "max_ms": v["max_ms"]}
               for (s, m), v in sorted(rows.items()) if v["after10"]]

    # Rule 2b: the one-sided cross-check. A spike line must have a timing row to explain it.
    mismatches = []
    for (seat, module), n in sorted(spikes.items()):
        row = rows.get((seat, module), {"after10": 0, "go": 0})
        allowed = row["after10"] + row["go"]
        if n > allowed:
            mismatches.append({"seat": seat, "module": module, "spike_lines": n, "allowed": allowed})

    mean_ms = m6_weighted([(b["mean"], b["ticks"]) for b in kept])
    buckets = m6_buckets(kept, before)
    growth = None
    if "800" in buckets and "900" in buckets and buckets["800"]["mean_ms"]:
        growth = buckets["900"]["mean_ms"] / buckets["800"]["mean_ms"]
    gen2 = m6_gen2_goal(gc2_rows, kept, writer_proof)
    if not allow_window_gen2 and gen2.get("bad_rows"):
        pre.append(f"{gen2['bad_rows']} unreadable gc2 row(s) (a matched row without two int gc_pause1_us / "
                   "gc_pause2_us, or an unmatched row with a non-int missing): the gen2 pause cannot be read (rc 2)")
    goals = [
        {"goal": "mean world tick < 20 ms", "value": mean_ms,
         "met": None if mean_ms is None else mean_ms < M6_GOAL_MEAN_MS, "note": "sim_agg windows, window 1 dropped"},
        {"goal": "p95 world tick < 30 ms", "value": None, "met": None,
         "note": "N/A: sim_agg has no per-tick world distribution (bot_tick_agg is the bot tick, GAP 3.1)"},
        {"goal": "p99 world tick < 40 ms", "value": None, "met": None,
         "note": "N/A: sim_agg has no per-tick world distribution (bot_tick_agg is the bot tick, GAP 3.1)"},
        gen2,
        {"goal": "tick growth 900 vs 800 <= +15%", "value": growth,
         "met": None if growth is None else growth <= M6_GOAL_GROWTH, "note": "bucket means"},
    ]
    bot = [b["bot"] for b in kept if b["bot"]]
    bot_note = ("bot_tick_agg p95/p99 upper bounds (us, log2 buckets): max p95 %d, max p99 %d"
                % (max(x[1] for x in bot), max(x[2] for x in bot))) if bot else "bot_tick_agg absent"

    if pre or mismatches:
        rc = 2
    elif total > 0:
        rc = 1
    else:
        rc = 0
    multi = structure is not None and structure[1] > 1
    return {
        "rc": rc,
        "game": info,
        "non_gate": bool(allow_window_gen2),
        "writer_proof": writer_proof,
        "gc2_rows_present": gc2_present,
        "gen2_source": gen2["source"],
        "preconditions": pre,
        "gate": {"ge5ms_after10_total": total, "nonzero_rows": nonzero,
                 "scope": "scope=game rows; ticks 0-10 excluded by the game-over and tick rules"},
        "cross_check": {"threshold_ms": M6_CROSS_CHECK_MS, "spike_lines": sum(spikes.values()),
                        "mismatches": mismatches, "log_drops": drops, "delivered_only": drops > 0,
                        "debug_log_split": not multi,
                        "note": ("debug.log is not split per game; with more than one game the spike counts are a "
                                 "superset, so the check can only fail, never falsely pass") if multi else ""},
        "goals": goals,
        "buckets": buckets,
        "bot_tick": bot_note,
        "windows_used": len(kept),
        "mean_ms": mean_ms,
    }


def m6_before_from(sim_lines, drops, source, info=None):
    kept = [b for b in m6_blocks(sim_lines) if b["n"] != 1]
    buckets = m6_buckets(kept)
    return {
        "source": source,
        "game": info,
        "window_1_dropped": True,
        "buckets": {k: v["mean_ms"] for k, v in buckets.items()},
        "ticks": {k: v["ticks"] for k, v in buckets.items()},
        "log_drops": drops,
        "floor": drops > 0,
        "note": "per-bucket mean world tick of the chosen game; with log_drops > 0 the window values are floors of the delivered lines only",
    }


def m6_markdown(result):
    if result.get("non_gate"):
        # a window-fallback read is never a gate verdict: no PASS/FAIL wording
        out = [f"# NON-GATE read, not an M6 verdict (window gen2 fallback): rc {result['rc']}", ""]
    else:
        verdict_word = {0: "PASS", 1: "FAIL", 2: "INVALID"}[result["rc"]]
        out = [f"# M6 verdict: rc {result['rc']} ({verdict_word})", ""]
    gi = result.get("game")
    if gi:
        out += [f"Game {gi['game']} of {gi['of']}: players {gi['players']}, map_cells {gi['map_cells']}, "
                f"max actors {gi['max_actors']}", ""]
    if result["preconditions"]:
        out.append("Preconditions (rc 2):")
        out += [f"- {p}" for p in result["preconditions"]]
        out.append("")
    g = result["gate"]
    out.append(f"Gate (rule 2): sum ge5ms_after10 = {g['ge5ms_after10_total']}")
    for r in g["nonzero_rows"]:
        out.append(f"- {r['seat']} {r['module']}: {r['ge5ms_after10']} (max_ms {r['max_ms']:.2f})")
    cc = result["cross_check"]
    out.append(f"Cross-check (rule 2b, spike lines >= {cc['threshold_ms']} ms after tick 10): {cc['spike_lines']} lines, "
               f"{len(cc['mismatches'])} mismatch(es); log drops {cc['log_drops']}"
               + (" (consistent as far as delivered)" if cc["delivered_only"] else ""))
    if cc.get("note"):
        out.append(f"Note: {cc['note']}")
    for x in cc["mismatches"]:
        out.append(f"- MISMATCH {x['seat']} {x['module']}: spike lines {x['spike_lines']} > allowed {x['allowed']}")
    out += ["", "| goal | value | met | note |", "|---|---|---|---|"]
    for gl in result["goals"]:
        v = "not measurable" if gl["value"] is None else f"{gl['value']:.2f}"
        met = {True: "met", False: "missed", None: "n/a"}[gl["met"]]
        out.append(f"| {gl['goal']} | {v} | {met} | {gl['note']} |")
    out += ["", f"Bot percentiles: {result['bot_tick']}", "",
            "| actors bucket | mean ms | ticks | BEFORE ms | delta ms |", "|---|---|---|---|---|"]
    for key, e in result["buckets"].items():
        mean = "n/a" if e["mean_ms"] is None else f"{e['mean_ms']:.2f}"
        before = f"{e['before_ms']:.2f}" if e.get("before_ms") is not None else "-"
        delta = f"{e['delta_ms']:+.2f}" if e.get("delta_ms") is not None else "-"
        out.append(f"| {key}-{int(key) + M6_BUCKET - 1} | {mean} | {e['ticks']} | {before} | {delta} |")
    return "\n".join(out)


def m6_main(args):
    """The verdict or the BEFORE JSON. A required input that is missing is an error (rc 2), never a skipped rule."""
    need = {"sim_agg": args.sim_agg, "debug_log": args.debug_log, "perf_log": args.perf_log}
    if not args.before_from:
        need.update({"build_json": args.build_json, "expected_bots": args.expected_bots,
                     "min_actors": args.min_actors})
    missing = [k for k, v in need.items() if v is None]
    if missing:
        print("missing required inputs: " + ", ".join("--" + k.replace("_", "-") for k in missing), file=sys.stderr)
        return 2
    for path in [args.sim_agg, args.debug_log, args.perf_log, args.build_json, args.before,
                 *(args.decision_jsonl or [])]:
        if path is not None and not os.path.isfile(path):
            print(f"not a file: {path}", file=sys.stderr)
            return 2
    if args.json_out and os.path.exists(args.json_out):
        print(f"refusing to overwrite {args.json_out}", file=sys.stderr)
        return 2

    segments = m6_segments(m6_lines(args.sim_agg))
    seg, err = m6_pick(segments, args.game)
    if err:
        print(err, file=sys.stderr)
        return 2
    game_no = args.game if args.game is not None else 1
    seg_info = m6_segment_info(seg)
    info = dict(seg_info, game=game_no, of=len(segments))
    drops_by_writer, _ends, _timeouts = scan_text_logs([args.debug_log, args.perf_log])
    drops = sum(drops_by_writer.values())

    if args.before_from:
        out = m6_before_from(seg, drops, args.sim_agg, info)
        rc = 0
    else:
        runs = m6_perf_runs(m6_lines(args.perf_log))
        if game_no > len(runs):
            print(f"chosen game {game_no} has no perf.log segment (perf.log has {len(runs)} run(s)): rc 2",
                  file=sys.stderr)
            return 2
        perf_sel = runs[game_no - 1]
        gc2_rows, writer_proof = None, False
        if args.decision_jsonl:
            rows, _bad = read_rows(args.decision_jsonl)
            gc2_rows = [r for r in rows if r.get("kind") == "gc2"]
            writer_proof = any(r.get("kind") == "gc_config" for r in rows)
        try:
            with open(args.build_json, encoding="utf-8") as handle:
                build = json.load(handle)
            before = None
            if args.before:
                with open(args.before, encoding="utf-8") as handle:
                    before = json.load(handle)
        except ValueError as exc:
            print(f"invalid JSON input: {exc}", file=sys.stderr)
            return 2
        out = m6_verdict(perf_sel, m6_lines(args.debug_log), seg, build, drops, args.min_actors,
                         args.expected_bots, before, gc2_rows, (len(runs), len(segments)), info,
                         allow_window_gen2=args.allow_window_gen2, writer_proof=writer_proof,
                         segment_started=bool(seg) and seg[0].startswith(SEGMENT_START))
        rc = out["rc"]
        print(m6_markdown(out))
    if args.json_out:
        with open(args.json_out, "x", encoding="utf-8") as handle:
            json.dump(out, handle, indent=2)
    else:
        print(json.dumps(out, indent=2))
    return rc


def main(argv=None):
    parser = argparse.ArgumentParser(description="Read-only summary of one DEV playtest log folder, or the M6 verdict.")
    parser.add_argument("folder", nargs="?")
    parser.add_argument("--tick-ms", type=int, default=None, help="ms per world tick, for the minutes line")
    parser.add_argument("--verdict", action="store_true",
                        help="the M6 gate verdict from log files (rc 0 PASS, 1 FAIL, 2 invalid)")
    parser.add_argument("--before-from", action="store_true", help="write the per-bucket BEFORE JSON from --sim-agg")
    parser.add_argument("--game", type=int, default=None,
                        help="1-based game in sim_agg.log; required when the log has more than one game")
    parser.add_argument("--perf-log", help="perf.log (BotModuleTiming scope=game rows)")
    parser.add_argument("--debug-log", help="debug.log ([BOT-MODULE-SPIKE] lines, LOG-IO drops)")
    parser.add_argument("--sim-agg", help="sim_agg.log (window, gc, scale, bot_tick_agg lines)")
    parser.add_argument("--decision-jsonl", nargs="+", default=None,
                        help="ONLY the chosen game's bot decision jsonl (never a multi-game set): gc_config writer proof and batch 0 gc2 rows")
    parser.add_argument("--build-json", help="prelaunch record: {\"dev\": true, \"repo\": ..., "
                                             "\"build_mod_commit\": <40-hex>, \"port_sha\": <40-hex>, "
                                             "\"alloc_b1_present\": true}")
    parser.add_argument("--before", help="BEFORE JSON from --before-from")
    parser.add_argument("--min-actors", type=int, default=None,
                        help="M6-ID minimum actor count (1290); required for --verdict (NW: 0)")
    parser.add_argument("--expected-bots", type=int, default=None,
                        help="bot seats that must have a scope=game block; required for --verdict")
    parser.add_argument("--allow-window-gen2", action="store_true",
                        help="non-gate reads only: allow the window gen2 fallback when no gc2 rows are given")
    parser.add_argument("--json-out", help="write the verdict or BEFORE JSON here (refused if it exists)")
    args = parser.parse_args(argv)
    if args.verdict or args.before_from:
        return m6_main(args)
    if not args.folder:
        parser.error("folder is required (or use --verdict / --before-from)")
    if not os.path.isdir(args.folder):
        print(f"not a folder: {args.folder}", file=sys.stderr)
        return 2
    print(render(summarize(args.folder, args.tick_ms)))
    return 0


if __name__ == "__main__":
    sys.exit(main())
