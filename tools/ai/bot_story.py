#!/usr/bin/env python3
"""BOT-DECISION-LOG-01 WP1 skeleton + WP5 anomaly detectors and --compare: summarise bot decision-log JSONL files.

Usage:
  python -I tools/ai/bot_story.py <cameo-bot-decision-*.jsonl>
  python -I tools/ai/bot_story.py <A.jsonl> --compare <B.jsonl>

Reads the records written by the DEV sink (BotDecisionLogSinkDev). Known kinds are summarised; unknown kinds are counted, not rejected.
Prints the header, the seats, the switch values, record counts per kind and module, the state-dump tick timeline and, per playing seat,
the anomaly detectors: crawl stall, idle buildable queue time, econ Starved share, refused outcomes and the top stall reasons.
--compare prints the same per-game metrics for two files side by side (mean over the playing seats) with the change.
Observation only: this reads files and writes to stdout; it never touches a game, a build or a log.
The per-seat plain-language story is a later work package.
"""

import argparse
import json
import sys
from collections import Counter, defaultdict
from itertools import groupby

SCHEMA_VERSION = 1
# Observation thresholds for the detectors; they describe the log, they are not bot knobs.
STALL_TICKS = 3000
# tech_upgrade and eng_sneak have no decision emitter in the T5 tree or any frozen patch: future-only.
REASON_TOPICS = ("garrison", "production_gate", "place_anywhere", "crawl_waste", "squad_fire", "team_push_sync", "unit_repair", "tech_upgrade", "tech_build", "eng_sneak", "mcv_delay_gate_pass")
# Module-shaped decision rows with no topic (REPAIR B _03 emits module=unit_repair, no topic).
REASON_MODULES = ("unit_repair",)


def first_key_hook(pairs):
    """Some decision rows carry a key twice (econ_state has two 'reason'); keep the first, which is the transition."""
    record = {}
    for key, value in pairs:
        record.setdefault(key, value)
    return record


def read_records(path):
    records = []
    bad = 0
    with open(path, encoding="utf-8") as handle:
        for number, raw in enumerate(handle, 1):
            raw = raw.strip()
            if not raw:
                continue
            try:
                record = json.loads(raw, object_pairs_hook=first_key_hook)
            except json.JSONDecodeError:
                bad += 1
                print(f"warning: line {number} is not valid JSON", file=sys.stderr)
                continue
            if record.get("v") != SCHEMA_VERSION:
                print(f"warning: line {number} has schema v={record.get('v')}, expected {SCHEMA_VERSION}", file=sys.stderr)
            records.append(record)
    return records, bad


def playing_seats(records):
    # Seat records carry the seat number in 'index' (state and decision rows carry it in 'seat').
    return sorted({r.get("index") for r in records
                   if r.get("kind") == "seat" and not r.get("non_combatant") and isinstance(r.get("index"), int)})


def span_ticks(records):
    return max((r["t"] for r in records if isinstance(r.get("t"), int)), default=0)


def crawl_stall(records):
    """Per seat: ticks stalled (the gap before each sample whose crawl has a target and no pick for STALL_TICKS) and the longest pick age.
    Approximate: the gap is measured between state samples (every 300 ticks), not per tick."""
    rows = sorted((r for r in records if r.get("kind") == "state" and r.get("module") == "crawl"
                   and isinstance(r.get("t"), int) and isinstance(r.get("seat"), int)),
                  key=lambda r: (r["seat"], r["t"]))
    result = {}
    for seat, group in groupby(rows, key=lambda r: r.get("seat")):
        stalled = 0
        longest = 0
        first_active = None
        prev = None
        for r in group:
            t = r["t"]
            if r.get("module_enabled") and r.get("has_target"):
                if first_active is None:
                    first_active = t
                last_pick = r.get("last_pick_tick")
                anchor = last_pick if isinstance(last_pick, int) and last_pick >= 0 else first_active
                age = t - anchor
                longest = max(longest, age)
                if age > STALL_TICKS and prev is not None:
                    stalled += t - prev
            prev = t
        result[seat] = {"stalled_ticks": stalled, "longest_pick_age": longest}
    return result


def queue_idle(records):
    """Per seat: ticks a production queue sat empty while something was buildable, out of the ticks observed."""
    totals = defaultdict(lambda: [0, 0])
    for r in records:
        if r.get("kind") == "unit_queue_busy" and isinstance(r.get("seat"), int):
            totals[r["seat"]][0] += int(r.get("ticks_empty_buildable") or 0)
            totals[r["seat"]][1] += int(r.get("ticks_observed") or 0)
    return {seat: {"idle_buildable_ticks": idle, "observed_ticks": seen} for seat, (idle, seen) in totals.items()}


def econ_starved(records):
    """Per seat: the share of the game spent in the 'Starved' economy state (from the econ_state transitions)."""
    events = defaultdict(list)
    for r in records:
        if r.get("kind") == "decision" and r.get("topic") == "econ_state" and isinstance(r.get("seat"), int):
            reason = str(r.get("reason", ""))
            if ">" in reason:
                before, after = reason.split(">", 1)
                events[r["seat"]].append((r.get("t", 0), before, after))
    end = span_ticks(records)
    result = {}
    for seat, ev in events.items():
        ev.sort()
        state = ev[0][1]
        prev = 0
        starved = 0
        for t, _before, after in ev:
            if state == "Starved":
                starved += max(0, t - prev)
            state, prev = after, t
        if state == "Starved":
            starved += max(0, end - prev)
        result[seat] = starved / end if end else 0.0
    return result


def refusals(records):
    """Per seat: refused outcomes counted by module and reason."""
    result = defaultdict(Counter)
    for r in records:
        if r.get("kind") == "outcome" and r.get("result") != "accepted" and isinstance(r.get("seat"), int):
            result[r["seat"]][f"{r.get('module')}:{r.get('reason')}"] += 1
    return result


def reason_histogram(records):
    """Per seat: decision reasons. One key per row: the topic if present, else the module (REASON_MODULES only); each row counts once."""
    result = defaultdict(Counter)
    for r in records:
        if r.get("kind") != "decision" or not isinstance(r.get("seat"), int):
            continue
        topic = r.get("topic")
        if topic in REASON_TOPICS:
            key = topic
        elif topic is None and r.get("module") in REASON_MODULES:
            key = r["module"]
        else:
            continue
        result[r["seat"]][f"{key}:{r.get('reason', r.get('decision'))}"] += 1
    return result


def mcv_deploy_logged(records):
    return any("deploy" in str(r.get("topic", "")) or "deploy" in str(r.get("order", "")) for r in records)


def print_anomalies(records):
    seats = playing_seats(records)
    print("anomalies (observation only; thresholds: stall > %d ticks):" % STALL_TICKS)
    if not seats:
        print("  no playing seats in the seat records")
        return
    span = span_ticks(records)
    crawl = crawl_stall(records)
    idle = queue_idle(records)
    starved = econ_starved(records)
    refs = refusals(records)
    reasons = reason_histogram(records)
    for seat in seats:
        c = crawl.get(seat, {})
        i = idle.get(seat, {})
        idle_pct = 100.0 * i["idle_buildable_ticks"] / i["observed_ticks"] if i.get("observed_ticks") else None
        starved_pct = 100.0 * starved[seat] if seat in starved else None
        top_refused = ", ".join(f"{k} x{n}" for k, n in refs[seat].most_common(3)) or "none"
        top_reasons = ", ".join(f"{k} x{n}" for k, n in reasons[seat].most_common(3)) or "none"
        print(f"  seat {seat}: crawl stalled {c.get('stalled_ticks', 'n/a')} of {span} ticks, longest pick age {c.get('longest_pick_age', 'n/a')}; "
              f"queue idle while buildable {'n/a' if idle_pct is None else '%.1f%%' % idle_pct}; "
              f"econ Starved {'n/a' if starved_pct is None else '%.1f%%' % starved_pct}")
        print(f"    refused outcomes: {top_refused}")
        print(f"    top decision reasons: {top_reasons}")
    if not mcv_deploy_logged(records):
        print("  MCV deploy to refinery latency: not logged in this build (no deploy record)")


def metrics(records):
    seats = playing_seats(records)
    span = span_ticks(records) or 1
    crawl = crawl_stall(records)
    idle = queue_idle(records)
    starved = econ_starved(records)
    refs = refusals(records)

    def mean(values):
        return sum(values) / len(values) if values else None

    return {
        "ticks": span,
        "crawl_stalled_pct": mean([100.0 * crawl[s]["stalled_ticks"] / span for s in seats if s in crawl]),
        "longest_pick_age": mean([crawl[s]["longest_pick_age"] for s in seats if s in crawl]),
        "queue_idle_buildable_pct": mean([100.0 * idle[s]["idle_buildable_ticks"] / idle[s]["observed_ticks"]
                                          for s in seats if idle.get(s, {}).get("observed_ticks")]),
        "econ_starved_pct": mean([100.0 * starved[s] for s in seats if s in starved]),
        "refused_outcomes": mean([sum(refs[s].values()) for s in seats]),
    }


def print_compare(path_a, a, path_b, b):
    print(f"compare: A={path_a}  B={path_b}")
    print(f"  {'metric':<26}{'A':>12}{'B':>12}{'B - A':>12}")
    for key in a:
        va, vb = a[key], b[key]
        fmt = (lambda v: "n/a" if v is None else (str(v) if key == "ticks" else f"{v:.1f}"))
        delta = "n/a" if va is None or vb is None else f"{vb - va:+.1f}"
        print(f"  {key:<26}{fmt(va):>12}{fmt(vb):>12}{delta:>12}")
    print("  means are over the playing seats that have the data; the two games need not share seats or factions.")


def summarise(records, bad):
    headers = [r for r in records if r.get("kind") == "header"]
    seats = [r for r in records if r.get("kind") == "seat"]
    switches = [r for r in records if r.get("kind") == "switch"]
    states = [r for r in records if r.get("kind") == "state"]
    counts = Counter((r.get("kind"), r.get("module", "")) for r in records)

    print(f"records: {len(records)}  bad lines: {bad}")
    if headers:
        h = headers[0]
        for key in ("game_uid", "map_title", "map_uid", "seed", "mod_sha", "engine_sha", "sha_source", "replay_name"):
            print(f"  {key}: {h.get(key)}")
    else:
        print("  no header record")

    print("seats:")
    for s in seats:
        print(f"  [{s.get('index')}] {s.get('name')} faction={s.get('faction')} non_combatant={s.get('non_combatant')}")

    print("switches:")
    for s in switches:
        print(f"  {s.get('module', '')}.{s.get('name')} = {s.get('value')}")

    print("counts by kind/module:")
    for (kind, module), n in sorted(counts.items(), key=lambda item: (str(item[0][0]), str(item[0][1]))):
        print(f"  {kind:<10} {module or '-':<24} {n}")

    ticks = sorted({r.get("t") for r in states if isinstance(r.get("t"), int)})
    if ticks:
        print(f"state dumps: {len(ticks)} ticks, first {ticks[0]}, last {ticks[-1]}")
    else:
        print("state dumps: none")
    print_anomalies(records)


def main(argv):
    parser = argparse.ArgumentParser(description="Summarise bot decision log files; anomaly detectors and --compare (WP5).")
    parser.add_argument("log", help="path to a cameo-bot-decision-*.jsonl file")
    parser.add_argument("--compare", metavar="OTHER", help="a second decision log: print the per-game metrics of both side by side")
    args = parser.parse_args(argv)
    if args.compare:
        records_a, _ = read_records(args.log)
        records_b, _ = read_records(args.compare)
        print_compare(args.log, metrics(records_a), args.compare, metrics(records_b))
        return 0
    records, bad = read_records(args.log)
    summarise(records, bad)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
