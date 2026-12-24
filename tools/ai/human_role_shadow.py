#!/usr/bin/env python3
"""Offline, DEV-record-only comparison of human and bot arsenal role signals.

This tool does not launch a game, train a model, or write a training exposure.
"""
from __future__ import annotations

import argparse
import json
import math
from pathlib import Path
import statistics
import sys

_SCRIPT_DIR = Path(__file__).resolve().parent
if str(_SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(_SCRIPT_DIR))

import replay_health
from unit_effect_exposure import signals


def _integer(value):
    return type(value) is int and value >= 0


def _ledger_by_type(row):
    arsenal = row.get("arsenal", [])
    if not isinstance(arsenal, list):
        raise ValueError("arsenal must be an array")
    result = {}
    for entry in arsenal:
        if not isinstance(entry, dict):
            raise ValueError("arsenal entries must be objects")
        actor_type = entry.get("type")
        if not isinstance(actor_type, str) or not actor_type or actor_type in result:
            raise ValueError("arsenal actor types must be unique nonempty strings")
        created = entry.get("created")
        killed = entry.get("killed_value")
        if not _integer(created) or not _integer(killed):
            raise ValueError("arsenal created and killed_value must be nonnegative integers")
        result[actor_type] = (created, killed)
    return result


def _seat_shadow(row):
    player = row.get("player")
    if not isinstance(player, dict):
        raise ValueError("match player must be an object")
    seat = player.get("seat")
    if not isinstance(seat, str) or not seat:
        raise ValueError("schema-3 match needs an anonymous seat key")
    faction = player.get("faction")
    if not isinstance(faction, str) or not faction:
        raise ValueError("match faction must be a nonempty string")
    opponents = row.get("opponents", [])
    if not isinstance(opponents, list):
        raise ValueError("opponents must be an array")
    enemy_factions = sorted({item.get("faction") for item in opponents
                             if isinstance(item, dict) and isinstance(item.get("faction"), str)
                             and item.get("faction")})
    ledger = _ledger_by_type(row)
    role_totals = {}
    unscored_types = 0
    unscored_created = 0
    for actor_type, facts in row["arsenal_roles"].items():
        created, killed = ledger.get(actor_type, (0, 0))
        role = facts["role"]
        cost = facts["cost"]
        armed = facts["armed"]
        if not armed or not role or cost <= 0:
            unscored_types += 1
            unscored_created += created
            continue
        total = role_totals.setdefault(role, {"created": 0, "credits_in": 0, "killed_value": 0})
        total["created"] += created
        total["credits_in"] += created * cost
        total["killed_value"] += killed

    milli_totals = {
        role: (value["killed_value"] * 1000, value["credits_in"] * 1000, value["created"])
        for role, value in role_totals.items()
    }
    role_signals = signals(milli_totals)
    roles = {}
    for role in sorted(role_totals):
        value = role_totals[role]
        roles[role] = {
            "created": value["created"],
            "credits_in": value["credits_in"],
            "killed_value": value["killed_value"],
            "signal": role_signals[role],
        }
    bot_type = player.get("bot_type")
    return {
        "game_uid": row["game_uid"],
        "seat": seat,
        "human": not bool(bot_type),
        "own_faction": faction,
        "enemy_factions": enemy_factions,
        "result": player.get("outcome", "undecided"),
        "roles": roles,
        "unscored": {"types": unscored_types, "created": unscored_created},
        "created_count_is_exposure_proxy": True,
    }


def records_for_game(lines, game_uid):
    if not isinstance(game_uid, str) or not game_uid:
        raise ValueError("game UID must be a nonempty string")
    rows = []
    skipped = 0
    seen = set()
    for line_number, line in enumerate(lines, 1):
        if not line.strip():
            continue
        row = replay_health.strict_json(line)
        if not isinstance(row, dict):
            continue
        if type(row.get("schema")) is not int or row["schema"] != 3 or row.get("game_uid") != game_uid:
            continue
        if "arsenal_roles" not in row:
            skipped += 1
            continue
        replay_health.validate_arsenal_roles(row["arsenal_roles"])
        shadow = _seat_shadow(row)
        if shadow["seat"] in seen:
            raise ValueError(f"duplicate seat in selected game at input line {line_number}")
        seen.add(shadow["seat"])
        rows.append(shadow)
    return sorted(rows, key=lambda row: row["seat"]), skipped


def _sign(value):
    return (value > 0) - (value < 0)


def summarize(rows):
    groups = {}
    for row in rows:
        human = row.get("human")
        faction = row.get("own_faction")
        roles = row.get("roles")
        if type(human) is not bool or not isinstance(faction, str) or not isinstance(roles, dict):
            raise ValueError("shadow row has an invalid seat summary")
        for role, facts in roles.items():
            if not isinstance(role, str) or not role or not isinstance(facts, dict):
                raise ValueError("shadow role row is invalid")
            signal = facts.get("signal")
            if signal is not None and (type(signal) not in (int, float) or not math.isfinite(signal)):
                raise ValueError("shadow signal must be finite or null")
            bucket = groups.setdefault((faction, role), {"human": [], "bot": [], "human_total": 0, "bot_total": 0})
            bucket["human_total" if human else "bot_total"] += 1
            if signal is not None:
                bucket["human" if human else "bot"].append(float(signal))

    output = []
    for (faction, role), bucket in sorted(groups.items()):
        bot_median = statistics.median(bucket["bot"]) if bucket["bot"] else None
        humans = bucket["human"]
        same_sign = (sum(_sign(value) == _sign(bot_median) for value in humans) / len(humans)
                     if humans and bot_median is not None else None)
        output.append({
            "faction": faction,
            "role": role,
            "human_samples": bucket["human_total"],
            "bot_samples": bucket["bot_total"],
            "human_scored": len(humans),
            "bot_scored": len(bucket["bot"]),
            "bot_median_signal": bot_median,
            "human_same_sign_share": same_sign,
            "human_signal_min": min(humans) if humans else None,
            "human_signal_max": max(humans) if humans else None,
            "human_signal_spread": max(humans) - min(humans) if humans else None,
        })
    return output


def _read_shadow_files(paths):
    rows = []
    for path in paths:
        with path.open(encoding="utf-8") as stream:
            for line in stream:
                if line.strip():
                    row = replay_health.strict_json(line)
                    if not isinstance(row, dict):
                        raise ValueError("shadow lines must be objects")
                    rows.append(row)
    return rows


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--matches", type=Path, help="completed DEV cameo-ai-matches.jsonl")
    mode.add_argument("--report", nargs="+", type=Path, help="previous shadow JSONL files")
    parser.add_argument("--game-uid", help="select one completed game")
    parser.add_argument("--out", type=Path, help="new shadow JSONL path")
    args = parser.parse_args(argv)
    try:
        if args.report is not None:
            if args.game_uid is not None or args.out is not None:
                parser.error("--report cannot be combined with --game-uid or --out")
            for row in summarize(_read_shadow_files(args.report)):
                print(json.dumps(row, sort_keys=True, separators=(",", ":")))
            return 0
        if not args.game_uid or args.out is None:
            parser.error("--matches needs --game-uid and --out")
        with args.matches.open(encoding="utf-8") as stream:
            rows, skipped = records_for_game(stream, args.game_uid)
        with args.out.open("x", encoding="utf-8", newline="\n") as output:
            for row in rows:
                output.write(json.dumps(row, sort_keys=True, separators=(",", ":")) + "\n")
        print(f"wrote {len(rows)} seat rows; skipped_without_arsenal_roles={skipped}", file=sys.stderr)
        return 0
    except (OSError, ValueError, TypeError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
