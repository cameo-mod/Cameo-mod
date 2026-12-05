#!/usr/bin/env python3
"""BOT-DECISION-LOG-01 WP1 skeleton: summarise one decision-log JSONL file.

Usage: python -I tools/ai/bot_story.py <cameo-bot-decision-*.jsonl>

Reads the schema v1 records written by the DEV sink (BotDecisionLogSinkDev):
header, seat, switch, state, decision. Prints the header, the seats, the switch
values, record counts per kind and module, and the state-dump tick timeline.
The per-seat plain-language story and --compare arrive in later work packages.
Observation only: this reads a file and writes to stdout; it never touches a game.
"""

import argparse
import json
import sys
from collections import Counter

SCHEMA_VERSION = 1


def read_records(path):
    records = []
    bad = 0
    with open(path, encoding="utf-8") as handle:
        for number, raw in enumerate(handle, 1):
            raw = raw.strip()
            if not raw:
                continue
            try:
                record = json.loads(raw)
            except json.JSONDecodeError:
                bad += 1
                print(f"warning: line {number} is not valid JSON", file=sys.stderr)
                continue
            if record.get("v") != SCHEMA_VERSION:
                print(f"warning: line {number} has schema v={record.get('v')}, expected {SCHEMA_VERSION}", file=sys.stderr)
            records.append(record)
    return records, bad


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


def main(argv):
    parser = argparse.ArgumentParser(description="Summarise one bot decision log file (WP1 skeleton).")
    parser.add_argument("log", help="path to a cameo-bot-decision-*.jsonl file")
    args = parser.parse_args(argv)
    records, bad = read_records(args.log)
    summarise(records, bad)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
