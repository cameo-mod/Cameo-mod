"""M9.11 first offline DEV evidence gate: enemy army estimates versus engine ArmyValue (proxy).

One pinned decision stream and a pinned (possibly cumulative) match JSONL.
Read-only diagnostics, no runtime reader, exposures, fitter or promotion.
Hashes attest bytes only. Approval and exact-build provenance are external.
"""
import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path
import re
from statistics import mean


MAX_LAG = 150
SAMPLE = 750
FIELDS = "tick,earned,spent,army_value,assets_value,kills_cost,deaths_cost,banked,idle_queues"


def require(ok, label):
    if not ok:
        raise ValueError(label)


def number(value, minimum=0):
    require(type(value) is int and minimum <= value <= 2**63 - 1, "invalid integer")
    return value


def seat(index):
    return f"seat_{number(index) + 1}"


def unique(pairs):
    obj = {}
    for key, value in pairs:
        require(key not in obj, "duplicate JSON key")
        obj[key] = value
    return obj


def reject_constant(_):
    raise ValueError("nonfinite JSON value")


# Public DEV contract shared with tools/observed_style/score_observed_style.py.
# An envelope describes common fields. Topics, samples and labels are consumer-specific.
INPUT_SCHEMA = {
    "decisions": {"v": 1, "fields": ("kind", "module", "seq", "t"),
                  "estimator_topics": ("enemy_estimate", "estimate_final")},
    "matches": {"schema": 3, "fields": ("game_uid", "record_id", "player"),
                "seat_field": "player.seat", "timeline_fields": FIELDS},
    "players": {"fields": ("schema", "game_uid", "record_id", "seat", "tick"),
                "style_schema": "cameo-player-event", "style_kind": "style_obs", "style_row_version": 2},
}


def read_pinned_jsonl(path, expected_sha256, stream):
    """Yield original dicts in file order for an INPUT_SCHEMA stream.

    Pass a path and a full SHA-256 hex string. Drain the iterator to EOF before
    scoring or publishing anything. The digest covers all raw bytes, including
    unrelated records. Discard all accumulated rows on any exception or early
    stop. No selection, deduplication, seat conversion or label derivation.
    The caller validates topic payloads and identity. The players file mixes
    events and samples, so only its common envelope is checked here.
    """
    require(isinstance(stream, str) and stream in INPUT_SCHEMA, "unsupported stream")
    contract = INPUT_SCHEMA[stream]
    expected = expected_sha256
    require(isinstance(expected, str), "invalid digest")
    require(re.fullmatch(r"[a-fA-F0-9]{64}", expected), "invalid digest")
    digest = hashlib.sha256()
    with Path(path).open("rb") as source:
        for i, raw in enumerate(source):
            digest.update(raw)
            row = json.loads(raw.decode("utf-8-sig" if i == 0 else "utf-8"),
                             object_pairs_hook=unique, parse_constant=reject_constant)
            require(type(row) is dict, "record shape")
            require(all(k in row for k in contract["fields"]), "missing stream field")
            if stream == "decisions":
                require(number(row["v"]) == contract["v"], "decision version")
            elif stream == "matches":
                require(number(row["schema"]) == contract["schema"], "match version")
                require(type(row["player"]) is dict and "seat" in row["player"], "match seat")
            yield row
    require(digest.hexdigest() == expected.lower(), "input hash mismatch")


def read_decisions(lines):
    header = end = None
    seats, finals = {}, {}
    observations = defaultdict(dict)
    for seq, row in enumerate(lines, 1):
        require(end is None and number(row["v"]) == 1 and number(row["seq"]) == seq,
                "decision sequence")
        kind, module = row["kind"], row["module"]
        require(kind not in ("gap", "error"), "incomplete decision log")
        if kind == "header":
            require(header is None, "multiple games")
            header = row
            uid = row["game_uid"]
            require(type(uid) is str and uid and uid == uid.strip(), "missing game uid")
        elif kind == "seat":
            key = seat(row["index"])
            require(key not in seats and type(row["non_combatant"]) is bool, "seat declaration")
            seats[key] = not row["non_combatant"]
        elif kind == "end" and module == "decision_log":
            end = number(row["t"])
            require(row["queue_stats"] is True and all(number(row[k]) == 0 for k in
                    ("refused_lines_total", "refused_batches_total", "queue_dropped", "queue_failed")),
                    "decision loss")
        elif kind == "decision" and module == "fog_memory":
            topic = row.get("topic")
            if topic not in INPUT_SCHEMA["decisions"]["estimator_topics"]:
                continue
            viewer, tick = seat(row["seat"]), number(row["t"])
            require(viewer not in finals, "duplicate or premature final")
            capped = number(row["rows_capped"])
            if topic == "estimate_final":
                require(number(row["passes"]) > 0 and number(row["published"]) == 1,
                        "unpublished estimate")
                finals[viewer] = (tick, capped)
                continue
            enemy = seat(row["enemy_seat"])
            by_tick = observations[viewer, enemy]
            require(viewer != enemy and tick not in by_tick, "invalid or duplicate estimate")
            require(number(row["restart"]) == 0, "restart")
            require(number(row["core_stale"]) in (0, 1), "stale flag")
            require(number(row["age"], -1) <= tick, "sight age")
            for key in ("estimate", "seen_now"):
                number(row[key])
            by_tick[tick] = row
    require(header is not None and end is not None and finals, "missing stream boundary")
    require(len(seats) == number(header["seat_count"]) and
            all(seat(i) in seats for i in range(len(seats))), "incomplete seat declarations")
    for viewer, (tick, _) in finals.items():
        require(seats.get(viewer) and tick == end, "final seat or tick")
    for (viewer, enemy), by_tick in observations.items():
        require(viewer in finals and seats.get(enemy) and max(by_tick) <= end, "unsealed pair")
        require(max(r["rows_capped"] for r in by_tick.values()) <= finals[viewer][1],
                "inconsistent cap counter")
    return header, end, seats, finals, observations


def read_truth(lines, uid, map_uid, seats):
    games = {}
    for row in lines:
        if row.get("game_uid") != uid:
            continue
        require(row["map_uid"] == map_uid, "map mismatch")
        key = row["player"]["seat"]
        require(number(row["schema"]) == 3 and seats.get(key) and key not in games,
                "ambiguous match seat")
        require(row["record_id"] == f"{uid}|{key}" and "takeover" not in row,
                "match identity or takeover")
        require(type(row["opponents"]) is list, "opponents")
        enemies = [p["seat"] for p in row["opponents"]]
        require(key not in enemies and len(set(enemies)) == len(enemies), "opponent identity")
        stats = row["stats"]
        require(stats["stats_timeline_fields"] == FIELDS, "timeline schema")
        timeline = stats["stats_timeline"]
        require(type(timeline) is list, "timeline shape")
        previous = -1
        values = {}
        for point in timeline:
            require(type(point) is list and len(point) == len(FIELDS.split(",")), "sample shape")
            tick = number(point[0])
            require(previous < tick <= number(row["duration_ticks"]), "timeline order")
            values[tick] = number(point[3])
            previous = tick
        games[key] = (set(enemies), values, number(row["duration_ticks"]))
    require(games and len({g[2] for g in games.values()}) == 1, "missing or mixed game truth")
    return games


def bucket(age):
    if age < 0:
        return "never_seen"
    if age == 0:
        return "current_sight"
    if age <= MAX_LAG:
        return "1_150"
    return "151_750" if age <= SAMPLE else "over_750"


def summarize(rows):
    relative = [r["relative_error"] for r in rows if r["relative_error"] is not None]
    return {"n": len(rows), "relative_n": len(relative), "zero_truth": len(rows) - len(relative),
            "bias_credits": mean(r["error"] for r in rows) if rows else None,
            "mae_credits": mean(abs(r["error"]) for r in rows) if rows else None,
            "relative_bias": mean(relative) if relative else None,
            "mean_absolute_relative_error": mean(map(abs, relative)) if relative else None}


def score(decision, decision_sha, matches, matches_sha):
    header, end, seats, finals, estimates = read_decisions(
        read_pinned_jsonl(decision, decision_sha, "decisions"))
    uid = header["game_uid"]
    require(type(header["map_uid"]) is str and header["map_uid"].strip(), "missing map uid")
    truth = read_truth(read_pinned_jsonl(matches, matches_sha, "matches"), uid, header["map_uid"], seats)
    require(all(v in truth for v in finals), "viewer absent from match")
    pairs = {(v, e) for v in finals for e in truth[v][0]}
    require(pairs and set(estimates) <= pairs, "invalid opponent pair")
    rows, coverage = [], []
    for viewer, enemy in sorted(pairs):
        require(enemy in truth and viewer in truth[enemy][0], "missing enemy or asymmetric pair")
        samples, duration = truth[enemy][1:]
        obs = estimates.get((viewer, enemy), {})
        samples = {t: v for t, v in samples.items() if t > 0}
        available = sorted(obs)
        cursor = missing = stale = matched = 0
        # The writer samples on the 750-tick grid. Keep missing slots visible.
        require(duration <= 2**31 - 1 and abs(duration - end) <= 1, "duration mismatch")
        require(all(t % SAMPLE == 0 for t in samples), "unsupported sample cadence")
        # Iterate actual samples only. Missing slots do not expand work on sparse inputs.
        slots = duration // SAMPLE
        holes = slots - len(samples)
        for tick, army in samples.items():
            while cursor < len(available) and available[cursor] <= tick:
                cursor += 1
            if not cursor:
                missing += 1
                continue
            when = available[cursor - 1]
            lag = tick - when
            if lag > MAX_LAG:
                stale += 1
                continue
            r = obs[when]
            error = r["estimate"] - army
            age = r["age"]
            rows.append(dict(seat=viewer, enemy_seat=enemy, tick=tick, estimate_tick=when,
                             lag=lag, age=age, age_bucket=bucket(age), seen_now=r["seen_now"],
                             core_stale=r["core_stale"], estimate=r["estimate"], army_value=army,
                             error=error, relative_error=error / army if army else None))
            matched += 1
        coverage.append(dict(seat=viewer, enemy_seat=enemy, samples=len(samples), missing_truth=holes,
                             observations=len(obs), matched=matched, no_previous=missing, stale=stale))
    groups = defaultdict(list)
    for row in rows:
        groups[row["seat"], row["enemy_seat"], row["age_bucket"]].append(row)
    caps = {v: finals[v][1] for v in sorted(finals)}
    partial = any(caps.values()) or any(c["missing_truth"] or not c["samples"] or
                                         c["matched"] != c["samples"] for c in coverage)
    return dict(schema="estimator-scorecard/1", game_uid=uid,
                reference="stats_timeline.army_value", proxy_only=True, max_lag_ticks=MAX_LAG,
                inputs_sha256={"decision": decision_sha.lower(), "matches": matches_sha.lower()},
                status="no_data" if not rows else "partial" if partial else "observed",
                coverage=coverage, capped_changes_by_viewer=caps, rows=rows, overall=summarize(rows),
                groups=[dict(seat=v, enemy_seat=e, age_bucket=b, **summarize(items))
                        for (v, e, b), items in sorted(groups.items())],
                unavailable=["mobile_army_breakdown", "income_by_source", "tech_tier", "production_spend",
                             "start_candidates", "classifier_confidence"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("decision", "decision_sha", "matches", "matches_sha"):
        parser.add_argument(key)
    args = parser.parse_args()
    try:
        report = score(**vars(args))
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.error(f"invalid offline evidence ({type(error).__name__})")
    print(json.dumps(report, sort_keys=True, allow_nan=False))
    return 0 if report["status"] == "observed" else 2


if __name__ == "__main__":
    raise SystemExit(main())
