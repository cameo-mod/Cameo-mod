"""Cross-check rank 121 writer records. No fitting or mutation.

The votes follow the collector in the tree (ScoutCooloffCredit over LearnEpisodes): a retarget later than the assignment plus the scout's
RetargetTicks plus one ScanInterval is censored by the collector, so it is logged but is no vote here either. The caller passes that sum
as horizon from the trusted build's settings (750 + 50 with the current defaults)."""
import json

import learn_all_game_validity as judge

KNOB = "scout.region_cooloff_ticks"


def _unique(items):
    result = {}
    for key, value in items:
        if key in result:
            raise ValueError("duplicate key")
        result[key] = value
    return result


def _integer(row, key, low=0):
    value = row.get(key)
    if type(value) is not int or value < low:
        raise ValueError(key)
    return value


def count(lines, uid, end, index, horizon):
    """One isolated decision stream. Check one enrolled seat's positive and negative votes."""
    header = ended = seat = False
    windows = {}
    owed = None
    up = down = late = last = 0
    for line in lines:
        row = json.loads(line, object_pairs_hook=_unique)
        kind = row["kind"]
        tick = _integer(row, "t")
        if ended or _integer(row, "v") != 1 or kind == "error" or tick > end:
            raise ValueError("decision stream")
        if kind == "header":
            if header or row["game_uid"] != uid or _integer(row, "seat_count") <= index:
                raise ValueError("header")
            header = True
        elif not header:
            raise ValueError("missing header")
        elif kind == "seat" and _integer(row, "index") == index:
            if seat or row["non_combatant"] is not False:
                raise ValueError("seat")
            seat = True
        elif kind == "end":
            if (tick != end or row["module"] != "decision_log" or row["queue_stats"] is not True
                    or any(_integer(row, k) for k in ("refused_lines_total", "refused_batches_total",
                                                       "queue_dropped", "queue_failed"))):
                raise ValueError("unclean terminal")
            ended = True
        elif kind == "decision" and row.get("decision") in ("scout_region_cooloff", "scout_cooloff_signal"):
            if _integer(row, "seat") != index:
                continue
            if row["module"] != "scout" or not seat or tick < last:
                raise ValueError("scout order")
            last = tick
            region = _integer(row, "region")
            assigned = _integer(row, "assigned_tick")
            stamp = region, assigned, tick
            if assigned > tick or (owed is not None and owed != stamp):
                raise ValueError("assignment")
            if row["decision"] == "scout_region_cooloff":
                duration = _integer(row, "cooloff_ticks")
                if not 750 <= duration <= 9000 or windows.get(region, (-1,))[0] == tick:
                    raise ValueError("duration or duplicate start")
                windows[region] = tick, tick + duration
                owed = None
                continue
            window = _integer(row, "cooloff_start"), _integer(row, "cooloff_end")
            if (owed is not None or row["knob"] != KNOB or windows.pop(region, None) != window
                    or assigned < window[0]):
                raise ValueError("missing or reused learned window")
            seen = _integer(row, "first_seen", -1)
            if row["dir"] == "up" and seen == -1 and 0 <= assigned - window[1] <= 750:
                up += tick - assigned <= horizon
                late += tick - assigned > horizon
                owed = stamp
            elif row["dir"] == "down" and window[0] <= seen < window[1] and seen <= tick:
                down += tick - assigned <= horizon
                late += tick - assigned > horizon
            else:
                raise ValueError("vote boundary")
    if not (header and seat and ended) or owed is not None:
        raise ValueError("incomplete evidence")
    return up, down, late


def check(game, uid, seq, end, index, decisions, exposures, horizon):
    if (type(index) is not int or index < 0 or type(seq) is not int or seq < 0
            or type(end) is not int or end < 0 or type(horizon) is not int or horizon <= 0
            or not isinstance(uid, str) or not uid
            or judge.judge_selected(game)[0] != judge.VALID
            or any(r["game_uid"] != uid for r in game.records)):
        raise ValueError("terminal identity")
    if not any(r["player"]["seat"] == f"seat_{index + 1}" and r["player"].get("bot_type")
               for r in game.records):
        raise ValueError("missing terminal bot")
    up, down, _ = count(decisions, uid, end, index, horizon)
    result = None if up + down < 3 else (up - down) / (up + down)
    found = []
    seats = set()
    for line in exposures:
        row = json.loads(line, object_pairs_hook=_unique)
        if row["game_id"] != uid or _integer(row, "seq") != seq or row["seat"] in seats:
            raise ValueError("foreign or duplicate exposure")
        seats.add(row["seat"])
        if row["seat"] == f"seat_{index}":
            found.extend(k for k in row["knobs"] if k["knob"] == KNOB)
    if len(found) != 1:
        raise ValueError("missing or duplicate rank 121")
    events = found[0]["events"]
    signal = found[0]["signal"]
    if ((_integer(events, "up"), _integer(events, "down")) != (up, down)
            or signal != result or isinstance(signal, bool)):
        raise ValueError("collector mismatch")
    return up, down, result
