"""Validity judge for one learn_all game (LEARN_ALL_GAME_VALIDITY_JUDGE_SPEC_02, delta over _01).

judge_game(matches_path, game_key) -> (verdict, reason); verdict is VALID, CENSORED or INVALID.
list_games(matches_path) -> [GameKey]; list_problems(matches_path) -> {game_uid: reason}.
GameKey = (game_uid, session_start): session_start is the recorded_utc text of the first record of one game of that uid.

Pure: reads cameo-ai-matches.jsonl only, writes nothing, stdlib only.

Splitting. The file is cumulative: one game_uid can cover several games (ac747195 in the stack03 evidence: six games, six
duplicate record_id pairs). A game is a run of one game_uid in file order. A new game starts when a record_id repeats inside
the current run, or when recorded_utc goes back in time. The games of one uid must not overlap in time; if they do, the uid
cannot be separated and every key of it is INVALID (list_problems gives the reason).

Rules for one game:
  1. One game: a record_id that repeats inside the key = INVALID ("duplicate record in one game").
  2. Every bot seat (a seat with bot_type anywhere in the game) has its own player record; else INVALID.
  3. A missing, empty or unreadable file, a truncated last line, or a line that is not a record = INVALID.
  4. DEV marker: every record has a non-empty mod_version string (only the DEV writer writes it); else INVALID.
  5. Natural end: every seat is won or lost and at least one seat won = VALID.
  6. A seat still undecided = CENSORED (a stop without a natural end; its receipt carries zero signal).
  7. Loaded save: GAP. A loaded save must be INVALID once BENCH M12 adds its header field. No such field exists yet,
     so it is not checked here.

Also INVALID: a schema other than 3 (the current writer), a seat with two player records, a seat outcome that differs between
the records that name it, an outcome outside won/lost/undecided, and a decided game with no winner.

Cap gap: the record has no cap or stop field. An undecided seat is the only proxy (rule 6); a cap that ends with every seat
decided cannot be detected here.
"""

import json
import re
from collections import namedtuple
from datetime import datetime, timedelta, timezone

VALID = "VALID"
CENSORED = "CENSORED"
INVALID = "INVALID"
SCHEMA = 3
OUTCOMES = ("won", "lost", "undecided")
MATCHES_NAME = "cameo-ai-matches.jsonl"

GameKey = namedtuple("GameKey", ["game_uid", "session_start"])


class MatchesError(Exception):
    """The matches file, or the key, does not read as one game."""


_UTC = re.compile(r"\A(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(\d{1,9}))?Z\Z")


def parse_utc(text):
    """recorded_utc as an aware datetime; the writer's 7-digit fraction is cut to microseconds."""
    match = _UTC.match(text) if isinstance(text, str) else None
    if match is None:
        raise MatchesError("recorded_utc %r is not an ISO UTC time" % (text,))
    base = datetime.strptime(match.group(1), "%Y-%m-%dT%H:%M:%S").replace(tzinfo=timezone.utc)
    micro = (match.group(2) or "")[:6].ljust(6, "0")
    return base + timedelta(microseconds=int(micro))


def read_records(matches_path):
    """Every line as a record object, in file order. Any integrity fault raises MatchesError."""
    try:
        with open(matches_path, "rb") as handle:
            data = handle.read()
    except OSError as exc:
        raise MatchesError("matches file unreadable: %s" % (exc.strerror or exc))
    if not data:
        raise MatchesError("matches file is empty: no records")
    if not data.endswith(b"\n"):
        raise MatchesError("matches file ends in a truncated line")
    records = []
    for number, raw in enumerate(data.split(b"\n")[:-1], start=1):
        try:
            record = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, ValueError):
            raise MatchesError("line %d is not JSON" % number)
        if not isinstance(record, dict) or not isinstance(record.get("game_uid"), str):
            raise MatchesError("line %d is not a record with a game_uid" % number)
        records.append(record)
    return records


def _split(uid_records):
    """The games of one uid as [(session_start, [records])], sorted by time. Raises MatchesError when they cannot be separated."""
    runs = []
    seen = set()
    last = None
    for record in uid_records:
        when = parse_utc(record.get("recorded_utc"))
        if not runs or (last is not None and when < last) or record.get("record_id") in seen:
            runs.append(([], []))
            seen = set()
        runs[-1][0].append(record)
        runs[-1][1].append(when)
        seen.add(record.get("record_id"))
        last = when
    spans = sorted(((min(times), max(times), recs) for recs, times in runs), key=lambda span: span[0])
    reach = None
    for start, end, _ in spans:
        if reach is not None and start <= reach:
            raise MatchesError("the games of this game_uid overlap in time: they cannot be separated")
        reach = end if reach is None else max(reach, end)
    return [(recs[0]["recorded_utc"], recs) for _, _, recs in spans]


def _games_by_uid(matches_path):
    """{game_uid: [(session_start, records)]}, or the reason string for a uid that cannot be separated."""
    by_uid = {}
    for record in read_records(matches_path):
        by_uid.setdefault(record["game_uid"], []).append(record)
    result = {}
    for uid, uid_records in by_uid.items():
        try:
            result[uid] = _split(uid_records)
        except MatchesError as exc:
            result[uid] = str(exc)
    return result


def list_games(matches_path):
    """Every separable game in the file, as GameKeys."""
    keys = []
    for uid, games in _games_by_uid(matches_path).items():
        if not isinstance(games, str):
            keys.extend(GameKey(uid, start) for start, _ in games)
    return keys


def list_problems(matches_path):
    """The uids that cannot be separated into games, with the reason."""
    return {uid: games for uid, games in _games_by_uid(matches_path).items() if isinstance(games, str)}


def select_game(matches_path, game_key):
    """The records of one game (the key's run). Raises MatchesError when the key is not one game of the file."""
    try:
        uid, start = game_key
    except (TypeError, ValueError):
        raise MatchesError("game_key must be (game_uid, session_start)")
    games = _games_by_uid(matches_path).get(uid)
    if games is None:
        raise MatchesError("no records for game_uid %s" % (uid,))
    if isinstance(games, str):
        raise MatchesError(games)
    for session, records in games:
        if session == start:
            return records
    raise MatchesError("no game of game_uid %s starts at %s" % (uid, start))


def judge_game(matches_path, game_key):
    """(verdict, reason) for one game: VALID (natural end), CENSORED (a seat undecided) or INVALID (see the module rules)."""
    try:
        records = select_game(matches_path, game_key)
    except MatchesError as exc:
        return INVALID, str(exc)
    return _judge_records(records)


def _judge_records(records):
    ids = [record.get("record_id") for record in records]
    if len(set(ids)) != len(ids):
        return INVALID, "duplicate record in one game"
    players = {}
    outcomes = {}
    bots = set()
    for record in records:
        if record.get("schema") != SCHEMA:
            return INVALID, "schema %r is not %d (the current writer)" % (record.get("schema"), SCHEMA)
        version = record.get("mod_version")
        if not isinstance(version, str) or not version.strip():
            return INVALID, "no DEV marker: mod_version is missing or empty (only the DEV writer writes it)"
        player = record.get("player")
        if not isinstance(player, dict) or not isinstance(player.get("seat"), str):
            return INVALID, "a record has no player seat"
        if player["seat"] in players:
            return INVALID, "seat %s has two player records in one game" % player["seat"]
        players[player["seat"]] = player
        entries = [player] + list(record.get("opponents") or []) + list(record.get("allies") or [])
        for entry in entries:
            if not isinstance(entry, dict) or not isinstance(entry.get("seat"), str):
                return INVALID, "a seat entry has no seat"
            seat, outcome = entry["seat"], entry.get("outcome")
            if outcome not in OUTCOMES:
                return INVALID, "seat %s has outcome %r (not won, lost or undecided)" % (seat, outcome)
            if outcomes.setdefault(seat, outcome) != outcome:
                return INVALID, "outcome conflict on seat %s: %s and %s" % (seat, outcomes[seat], outcome)
            if entry.get("bot_type"):
                bots.add(seat)
    for seat in sorted(bots):
        if seat not in players:
            return INVALID, "bot seat %s has no player record in this game" % seat
    if "undecided" in outcomes.values():
        count = sum(1 for value in outcomes.values() if value == "undecided")
        return CENSORED, "%d seat(s) undecided: a stop without a natural end" % count
    winners = sum(1 for value in outcomes.values() if value == "won")
    if winners == 0:
        return INVALID, "every seat is decided but none won"
    return VALID, "natural end: %d seats decided, %d won" % (len(outcomes), winners)
