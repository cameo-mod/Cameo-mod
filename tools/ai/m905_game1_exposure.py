"""Offline M9.05 Game-1 receipt and exposure join for the pinned v2 writer."""
from datetime import datetime, timedelta, timezone

import fit_learn_all as fitter
import learn_all_game_validity as matches


WIRE_VERSION = 2
WIRE_FIELDS = 57
WIRE_SHA256 = "3410ee970d56252b5a9ef99d61ae02e4adf4aae433b3b934dc968a191be5ff6f"


class Refused(ValueError):
    """The Game-1 identity or seat join is invalid."""


def _wire_vector(record):
    identity = record.get("feature_contract")
    if (not isinstance(identity, dict) or set(identity) != {"version", "sha256"}
            or type(identity["version"]) is not int or identity["version"] != WIRE_VERSION
            or identity["sha256"] != WIRE_SHA256):
        return None
    wire = record.get("map_features")
    if not isinstance(wire, list) or len(wire) != WIRE_FIELDS:
        return None
    vector = []
    for field in wire:
        if (not isinstance(field, dict) or set(field) != {"present", "value"}
                or type(field["present"]) is not bool or type(field["value"]) is not int
                or not -(2 ** 31) <= field["value"] < 2 ** 31):
            return None
        present, value = field["present"], field["value"]
        if not present and value != -1:
            return None
        vector.append((present, value))
    return tuple(vector)


def join_game1(receipt_path, matches_path, terminal_key, seat_indices, records, required_indices):
    """Return joined records and feature status. The custody caller supplies the terminal key.

    terminal_key is (GameUid, exposure load sequence, matches session_start);
    seat_indices are enrolled bot indices in World.Players, with at least two
    bots. Inputs must belong to the same custody-verified capture. This helper writes no files.
    """
    try:
        game_id, seq, session_start = terminal_key
    except (TypeError, ValueError) as exc:
        raise Refused("terminal key must name a game, load sequence and matches session") from exc
    if (not isinstance(game_id, str) or fitter.GAME_ID.fullmatch(game_id) is None
            or type(seq) is not int or seq < 0 or not isinstance(session_start, str)):
        raise Refused("invalid terminal identity")
    receipt_game, receipt_seq, error = fitter.load_receipt(receipt_path)
    if error or (receipt_game, receipt_seq) != (game_id, seq):
        raise Refused("receipt and terminal identity differ")
    try:
        load_time = datetime(1970, 1, 1, tzinfo=timezone.utc) + timedelta(seconds=seq)
        game = matches.select_game(matches_path, (game_id, session_start))
        end_time = matches.parse_utc(game.session_start)
        intervening = any(key.game_uid == game_id and key.session_start != session_start
                          and load_time <= matches.parse_utc(key.session_start) < end_time
                          for key in matches.list_games(matches_path))
    except (matches.MatchesError, OverflowError, ValueError) as exc:
        raise Refused("terminal matches session could not be selected") from exc
    if end_time < load_time or intervening:
        raise Refused("terminal matches session does not match the exposure load interval")
    if matches.judge_selected(game)[0] != matches.VALID:
        raise Refused("terminal matches session is not a valid natural end")

    indices = tuple(seat_indices)
    if (len(indices) < 2 or any(type(i) is not int or i < 0 for i in indices)
            or len(set(indices)) != len(indices)):
        raise Refused("invalid enrolled bot seat indices")
    match_seats = {row["player"]["seat"] for row in game.records if row["player"].get("bot_type")}
    if match_seats != {f"seat_{i + 1}" for i in indices}:
        raise Refused("matches bot seats differ from enrolment")
    by_seat = {f"seat_{i}": None for i in indices}
    for record in records:
        if (not isinstance(record, dict) or record.get("game_id") != game_id
                or type(record.get("seq")) is not int or record["seq"] != seq):
            raise Refused("exposure and terminal identity differ")
        seat = record.get("seat")
        if not isinstance(seat, str) or seat not in by_seat or by_seat[seat] is not None:
            raise Refused("duplicate or unexpected exposure seat")
        by_seat[seat] = record
    if any(record is None for record in by_seat.values()):
        raise Refused("missing exposure seat")
    joined = tuple(by_seat[f"seat_{i}"] for i in sorted(indices))
    if fitter.check_records(joined)[2] is not None:
        raise Refused("malformed exposure payload")

    required = tuple(required_indices)
    if any(type(i) is not int or not 0 <= i < WIRE_FIELDS for i in required) or len(set(required)) != len(required):
        raise Refused("invalid required map field indices")
    vectors = tuple(_wire_vector(record) for record in joined) if required else ()
    if (vectors and all(vector is not None for vector in vectors)
            and all(vectors[0][i][0] and all(vector[i] == vectors[0][i] for vector in vectors[1:])
                    for i in required)):
        return joined, "MEASURED"
    # Preserve A inputs and event bookkeeping for the pinned fitter on a feature hold.
    a_only = tuple({key: value for key, value in record.items()
                    if key not in ("feature_contract", "map_features")} for record in joined)
    return a_only, "HOLD_FEATURE" if required else "EMPTY"
