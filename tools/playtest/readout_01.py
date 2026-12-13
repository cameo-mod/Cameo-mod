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

TIMING_RE = re.compile(r"BotModuleTiming .*? seat=(\S+) scope=game module=(\S+) .*?ge5ms_after10=(\d+) .*?go_calls=(\d+)")
SPIKE_RE = re.compile(r"\[BOT-MODULE-SPIKE\]\[WT (\d+)\] seat=([^#\s]+)#\S* module=(\S+) = ([0-9.]+) ms")
WINDOW_RE = re.compile(r"^window n=(\d+) tick_from=(\d+) tick_to=(\d+) world_ticks=(\d+) wall_ms=\S+ "
                       r"world_tick_total_ms=\S+ world_tick_mean_ms=([0-9.]+) world_tick_max_ms=([0-9.]+)")
GC_RE = re.compile(r"^gc gen0=(\d+) gen1=(\d+) gen2=(\d+) pause_ms=([0-9.]+)")
BOT_TICK_RE = re.compile(r"^bot_tick_agg ticks=\d+ overflow_ticks=\d+ max_us=\d+ p50_us_le=(\d+) p95_us_le=(\d+) p99_us_le=(\d+)")


def m6_lines(path):
    with open(path, encoding="utf-8", errors="replace") as handle:
        return handle.read().splitlines()


def m6_timing(lines):
    """(seat, module) -> {after10, go} from the scope=game rows; and the number of duplicate rows."""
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
        rows[key] = {"after10": int(m.group(3)), "go": int(m.group(4))}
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
    """One dict per sim_agg window: its tick count and mean/max world tick, its gc line, its scale actors and its bot_tick_agg."""
    blocks, cur = [], None
    for line in lines:
        m = WINDOW_RE.match(line)
        if m:
            cur = {"n": int(m.group(1)), "ticks": int(m.group(4)), "mean": float(m.group(5)),
                   "max": float(m.group(6)), "gen2": 0, "pause_ms": 0.0, "actors": None, "bot": None}
            blocks.append(cur)
            continue
        if cur is None:
            continue
        g = GC_RE.match(line)
        if g:
            cur["gen2"], cur["pause_ms"] = int(g.group(3)), float(g.group(4))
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


def m6_port(build):
    """(ok, note): the GAP 3.1 port commit is an ancestor of the build's mod commit (read-only git)."""
    repo, port, mod = build.get("repo"), build.get("port_sha"), build.get("mod_sha")
    if not (repo and port and mod):
        return False, "build record lacks repo, port_sha or mod_sha"
    proc = subprocess.run(["git", "-C", repo, "merge-base", "--is-ancestor", port, mod],
                          capture_output=True, text=True)
    if proc.returncode == 0:
        return True, f"port {port[:9]} is an ancestor of build {mod[:9]}"
    if proc.returncode == 1:
        return False, f"port {port[:9]} is not an ancestor of build {mod[:9]}"
    return False, f"git merge-base failed (exit {proc.returncode}): {proc.stderr.strip()}"


M6_BATCH1_COMMIT = "9088041a"  # ALLOC-GC batch 1 (ruling, prelaunch field alloc_b1_present)


def m6_batch1(build):
    """(ok, note): the prelaunch field alloc_b1_present must be true. It records
    `git merge-base --is-ancestor 9088041a <build_mod_commit>`. When the record names the repo, the
    ancestry is checked live too (read-only git), so a wrong recorded bool cannot pass."""
    if not build or build.get("alloc_b1_present") is not True:
        return False, "alloc_b1_present is not true"
    commit = build.get("build_mod_commit")
    if not commit:
        return False, "build record lacks build_mod_commit (needed to reproduce alloc_b1_present)"
    repo = build.get("repo")
    if not repo:
        return True, f"{M6_BATCH1_COMMIT} recorded as an ancestor of build {commit[:9]} (no repo to re-check)"
    proc = subprocess.run(["git", "-C", repo, "merge-base", "--is-ancestor", M6_BATCH1_COMMIT, commit],
                          capture_output=True, text=True)
    if proc.returncode == 0:
        return True, f"{M6_BATCH1_COMMIT} is an ancestor of build {commit[:9]}"
    if proc.returncode == 1:
        return False, f"{M6_BATCH1_COMMIT} is not an ancestor of build {commit[:9]}, but alloc_b1_present is true"
    return False, f"git merge-base failed (exit {proc.returncode}): {proc.stderr.strip()}"


def m6_verdict(perf_lines, debug_lines, sim_lines, build, drops, min_actors=None, expected_bots=None, before=None):
    pre = []
    if not build or build.get("dev") is not True:
        pre.append("build record missing, or dev is not true (a DEV build is required)")
    port_ok, port_note = m6_port(build) if build else (False, "no build record")
    if not port_ok:
        pre.append("GAP 3.1 port not in the build: " + port_note)
    b1_ok, b1_note = m6_batch1(build)
    if not b1_ok:
        pre.append("batch 1 (ALLOC-GC, 9088041a) not in the build: " + b1_note)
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
    nonzero = [{"seat": s, "module": m, "ge5ms_after10": v["after10"]}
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
    worst_pause = max((b["pause_ms"] for b in kept), default=None)
    gen2_in_play = sum(b["gen2"] for b in kept)
    goals = [
        {"goal": "mean world tick < 20 ms", "value": mean_ms,
         "met": None if mean_ms is None else mean_ms < M6_GOAL_MEAN_MS, "note": "sim_agg windows, window 1 dropped"},
        {"goal": "p95 world tick < 30 ms", "value": None, "met": None,
         "note": "N/A: sim_agg has no per-tick world distribution (bot_tick_agg is the bot tick, GAP 3.1)"},
        {"goal": "p99 world tick < 40 ms", "value": None, "met": None,
         "note": "N/A: sim_agg has no per-tick world distribution (bot_tick_agg is the bot tick, GAP 3.1)"},
        {"goal": "gen2 pause < 40 ms", "value": worst_pause,
         "met": None if worst_pause is None else worst_pause < M6_GOAL_PAUSE_MS,
         "note": f"window pause_ms is an upper bound on any single gen2 pause; gen2 in play {gen2_in_play}"},
        {"goal": "tick growth 900 vs 800 <= +15%", "value": growth,
         "met": None if growth is None else growth <= M6_GOAL_GROWTH, "note": "bucket means"},
    ]
    if port_ok:
        bot = [b["bot"] for b in kept if b["bot"]]
        bot_note = ("bot_tick_agg p95/p99 upper bounds (us, log2 buckets): max p95 %d, max p99 %d"
                    % (max(x[1] for x in bot), max(x[2] for x in bot))) if bot else "bot_tick_agg absent"
    else:
        bot_note = "N/A (GAP 3.1): the port commit is not in the build"

    if pre or mismatches:
        rc = 2
    elif total > 0:
        rc = 1
    else:
        rc = 0
    return {
        "rc": rc,
        "preconditions": pre,
        "gate": {"ge5ms_after10_total": total, "nonzero_rows": nonzero, "scope": "scope=game rows, ticks 0-10 excluded by the game-over and tick rules"},
        "cross_check": {"threshold_ms": M6_CROSS_CHECK_MS, "spike_lines": sum(spikes.values()),
                        "mismatches": mismatches, "log_drops": drops, "delivered_only": drops > 0},
        "goals": goals,
        "buckets": buckets,
        "bot_tick": bot_note,
        "windows_used": len(kept),
        "mean_ms": mean_ms,
    }


def m6_before_from(sim_lines, drops, source):
    kept = [b for b in m6_blocks(sim_lines) if b["n"] != 1]
    buckets = m6_buckets(kept)
    return {
        "source": source,
        "window_1_dropped": True,
        "buckets": {k: v["mean_ms"] for k, v in buckets.items()},
        "ticks": {k: v["ticks"] for k, v in buckets.items()},
        "log_drops": drops,
        "floor": drops > 0,
        "note": "per-bucket mean world tick; with log_drops > 0 the window values are floors of the delivered lines only",
    }


def m6_markdown(result):
    out = [f"# M6 verdict: rc {result['rc']} ({'PASS' if result['rc'] == 0 else 'FAIL' if result['rc'] == 1 else 'INVALID'})", ""]
    if result["preconditions"]:
        out.append("Preconditions (rc 2):")
        out += [f"- {p}" for p in result["preconditions"]]
        out.append("")
    g = result["gate"]
    out.append(f"Gate (rule 2): sum ge5ms_after10 = {g['ge5ms_after10_total']}")
    for r in g["nonzero_rows"]:
        out.append(f"- {r['seat']} {r['module']}: {r['ge5ms_after10']}")
    cc = result["cross_check"]
    out.append(f"Cross-check (rule 2b, spike lines >= {cc['threshold_ms']} ms after tick 10): {cc['spike_lines']} lines, "
               f"{len(cc['mismatches'])} mismatch(es); log drops {cc['log_drops']}"
               + (" (consistent as far as delivered)" if cc["delivered_only"] else ""))
    for x in cc["mismatches"]:
        out.append(f"- MISMATCH {x['seat']} {x['module']}: spike lines {x['spike_lines']} > allowed {x['allowed']}")
    out += ["", "| goal | value | met | note |", "|---|---|---|---|"]
    for gl in result["goals"]:
        v = "not measurable" if gl["value"] is None else f"{gl['value']:.2f}"
        met = {True: "met", False: "missed", None: "n/a"}[gl["met"]]
        out.append(f"| {gl['goal']} | {v} | {met} | {gl['note']} |")
    out += ["", f"Bot percentiles: {result['bot_tick']}", "", "| actors bucket | mean ms | ticks | BEFORE ms | delta ms |", "|---|---|---|---|---|"]
    for key, e in result["buckets"].items():
        mean = "n/a" if e["mean_ms"] is None else f"{e['mean_ms']:.2f}"
        before = f"{e['before_ms']:.2f}" if e.get("before_ms") is not None else "-"
        delta = f"{e['delta_ms']:+.2f}" if e.get("delta_ms") is not None else "-"
        out.append(f"| {key}-{int(key) + M6_BUCKET - 1} | {mean} | {e['ticks']} | {before} | {delta} |")
    return "\n".join(out)


def m6_main(args):
    need = ["sim_agg", "debug_log"] + ([] if args.before_from else ["perf_log"])
    missing = [n for n in need if getattr(args, n) is None]
    if missing:
        print("missing inputs: " + ", ".join("--" + n.replace("_", "-") for n in missing), file=sys.stderr)
        return 2
    for n in need:
        if not os.path.isfile(getattr(args, n)):
            print(f"not a file: {getattr(args, n)}", file=sys.stderr)
            return 2
    if args.json_out and os.path.exists(args.json_out):
        print(f"refusing to overwrite {args.json_out}", file=sys.stderr)
        return 2
    paths = [args.debug_log] + ([] if args.before_from else [args.perf_log])
    drops_by_writer, _ends, _timeouts = scan_text_logs(paths)
    drops = sum(drops_by_writer.values())
    sim = m6_lines(args.sim_agg)
    if args.before_from:
        out = m6_before_from(sim, drops, args.sim_agg)
        rc = 0
    else:
        build = None
        if args.build_json:
            with open(args.build_json, encoding="utf-8") as handle:
                build = json.load(handle)
        before = None
        if args.before:
            with open(args.before, encoding="utf-8") as handle:
                before = json.load(handle)
        out = m6_verdict(m6_lines(args.perf_log), m6_lines(args.debug_log), sim, build, drops,
                         args.min_actors, args.expected_bots, before)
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
    parser.add_argument("--verdict", action="store_true", help="the M6 gate verdict from log files (rc 0 PASS, 1 FAIL, 2 invalid)")
    parser.add_argument("--before-from", action="store_true", help="write the per-bucket BEFORE JSON from --sim-agg")
    parser.add_argument("--perf-log", help="perf.log (BotModuleTiming scope=game rows)")
    parser.add_argument("--debug-log", help="debug.log ([BOT-MODULE-SPIKE] lines, LOG-IO drops)")
    parser.add_argument("--sim-agg", help="sim_agg.log (window, gc, scale, bot_tick_agg lines)")
    parser.add_argument("--build-json", help="prelaunch record: {\"dev\": true, \"mod_sha\": ..., \"port_sha\": ..., \"repo\": ...}")
    parser.add_argument("--before", help="BEFORE JSON from --before-from")
    parser.add_argument("--min-actors", type=int, default=None, help="M6-ID minimum actor count (e.g. 1290); below it the run is void")
    parser.add_argument("--expected-bots", type=int, default=None, help="bot seats that must have a scope=game block")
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
