"""Validity judge for one learn_all game (LEARN_ALL_GAME_VALIDITY_JUDGE_SPEC_02, delta over _01; Workhorse F1 successor).

select_game(matches_path, game_key) -> Game; judge_game(matches_path, game_key) -> (verdict, reason).
judge_selected(game) -> (verdict, reason); select_latest(matches_path) -> (GameKey, Game) for the game just played.
list_games(matches_path) -> [GameKey]; list_problems(matches_path) -> {label: reason}.
Verdict is VALID, CENSORED or INVALID. GameKey = (game_uid, session_start): session_start is the recorded_utc text of the
first record of one game of that uid.

Pure: reads cameo-ai-matches.jsonl only, writes nothing, stdlib only.

Splitting. The file is cumulative: one game_uid can cover several games (ac747195 in the stack03 evidence: six games, six
duplicate record_id pairs). A game is a run of one game_uid in file order. A new game starts when a record_id repeats inside
the current run, or when recorded_utc goes back in time. The games of one uid must not overlap in time; if they do, the uid
cannot be separated and every key of it is INVALID (list_problems gives the reason).

Damaged lines. A line that is not JSON, not a record with a game_uid, or a last line with no final newline is damaged. A
damaged line poisons only its neighbours: the game just before it and the game just after it, in file order, are INVALID,
because a torn append can hit either side. Every other game is judged as normal. list_problems gives each damaged line
("line N") with the games next to it. A file fault (missing, empty or unreadable file, or a file with no record) leaves no
key to judge: judge_game is INVALID for every key, and the writer refuses it (exit 5).

Rules for one game:
  1. One game: a record_id that repeats inside the key = INVALID ("duplicate record in one game").
  2. Every bot seat (a seat with bot_type anywhere in the game) has its own player record; else INVALID.
  3. A game next to a damaged line = INVALID (see above).
  4. DEV marker: every record has a non-empty mod_version string (only the DEV writer writes it); else INVALID.
  5. Natural end: every seat is won or lost and at least one seat won = VALID.
  6. A seat still undecided = CENSORED (a stop without a natural end; its receipt carries zero signal).
  7. Loaded save: closed at the source. AiMatchLogWriterDev.WorldLoaded excludes a loaded save for the world's lifetime
     (Eligible(..., world.IsLoadingGameSave, ...), AiMatchLogWriterDev.cs:82 and :422-425), so it writes no record. The
     BENCH M12 header field, once it exists, is a second guard; it is not checked here yet.

Also INVALID: a schema other than 3 (the current writer), a seat with two player records, a seat outcome that differs between
the records that name it, an outcome outside won/lost/undecided, and a decided game with no winner.

Cap gap: the record has no cap or stop field. An undecided seat is the only proxy (rule 6); a cap that ends with every seat
decided cannot be detected here.
"""

import bisect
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
# records: the game's record dicts in file order; fault: None, or the reason a damaged neighbour line makes it INVALID.
Game = namedtuple("Game", ["session_start", "records", "fault"])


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


def _load(matches_path):
    """(items, faults): the good records as (line, record) in file order, and the damaged lines as (line, why).
    A missing, empty or unreadable file, or one with no record, raises MatchesError: a file fault, no key can be judged."""
    try:
        with open(matches_path, "rb") as handle:
            data = handle.read()
    except OSError as exc:
        raise MatchesError("matches file unreadable: %s" % (exc.strerror or exc))
    if not data:
        raise MatchesError("matches file is empty: no records")
    pieces = data.split(b"\n")
    torn = pieces[-1] != b""
    items = []
    faults = []
    for number, raw in enumerate(pieces[:-1], start=1):
        try:
            record = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, ValueError):
            faults.append((number, "not JSON"))
            continue
        if not isinstance(record, dict) or not isinstance(record.get("game_uid"), str):
            faults.append((number, "not a record with a game_uid"))
            continue
        items.append((number, record))
    if torn:
        faults.append((len(pieces), "truncated: no final newline"))
    if not items:
        raise MatchesError("matches file has no record")
    return items, faults


def _runs(uid_items):
    """The games of one uid as [(session_start, [(line, record)])], sorted by time.
    Raises MatchesError when the games overlap in time: they cannot be separated."""
    runs = []
    seen = set()
    last = None
    for line, record in uid_items:
        when = parse_utc(record.get("recorded_utc"))
        if not runs or (last is not None and when < last) or record.get("record_id") in seen:
            runs.append(([], []))
            seen = set()
        runs[-1][0].append((line, record))
        runs[-1][1].append(when)
        seen.add(record.get("record_id"))
        last = when
    spans = sorted(((min(times), max(times), items) for items, times in runs), key=lambda span: span[0])
    reach = None
    for start, end, _ in spans:
        if reach is not None and start <= reach:
            raise MatchesError("the games of this game_uid overlap in time: they cannot be separated")
        reach = end if reach is None else max(reach, end)
    return [(items[0][1]["recorded_utc"], items) for _, _, items in spans]


def _scan(matches_path):
    """(games, inseparable, damage).
    games = {game_uid: [Game]} for every uid whose games can be separated.
    inseparable = {game_uid: reason} for a uid whose games overlap in time.
    damage = {"line N": reason} for each damaged line; the reason names the games next to it."""
    items, faults = _load(matches_path)
    by_uid = {}
    for line, record in items:
        by_uid.setdefault(record["game_uid"], []).append((line, record))
    inseparable = {}
    owner = {}  # good line -> (game_uid, run index); run index None when the uid is inseparable
    runs_by_uid = {}
    for uid, uid_items in by_uid.items():
        try:
            runs = _runs(uid_items)
        except MatchesError as exc:
            inseparable[uid] = str(exc)
            for line, _ in uid_items:
                owner[line] = (uid, None)
            continue
        runs_by_uid[uid] = runs
        for index, (_, run) in enumerate(runs):
            for line, _ in run:
                owner[line] = (uid, index)
    good_lines = sorted(owner)
    poison = {}
    damage = {}
    for line, why in faults:
        at = bisect.bisect_left(good_lines, line)
        neighbours = [good_lines[i] for i in (at - 1, at) if 0 <= i < len(good_lines)]
        named = set()
        for near in neighbours:
            uid, index = owner[near]
            named.add(uid)
            if index is not None:
                poison.setdefault((uid, index), []).append("line %d (%s)" % (line, why))
        damage["line %d" % line] = "line %d is damaged (%s); the game(s) next to it are INVALID: %s" % (
            line, why, ", ".join(sorted(named)))
    games = {}
    for uid, runs in runs_by_uid.items():
        games[uid] = [
            Game(start, [record for _, record in run],
                 "damaged line next to this game in the matches file: " + "; ".join(poison[(uid, index)])
                 if (uid, index) in poison else None)
            for index, (start, run) in enumerate(runs)]
    return games, inseparable, damage


def list_games(matches_path):
    """Every separable game in the file, as GameKeys (a game next to a damaged line is listed too, and judged INVALID)."""
    games, _, _ = _scan(matches_path)
    return [GameKey(uid, game.session_start) for uid, uid_games in games.items() for game in uid_games]


def list_problems(matches_path):
    """{label: reason}: each uid that cannot be separated into games (label = the uid), and each damaged line (label =
    "line N", with the games next to it)."""
    _, inseparable, damage = _scan(matches_path)
    problems = dict(inseparable)
    problems.update(damage)
    return problems


def select_game(matches_path, game_key):
    """The Game of one key. Raises MatchesError when the key is not one game of the file."""
    try:
        uid, start = game_key
    except (TypeError, ValueError):
        raise MatchesError("game_key must be (game_uid, session_start)")
    games, inseparable, _ = _scan(matches_path)
    if uid not in games:
        if uid in inseparable:
            raise MatchesError(inseparable[uid])
        raise MatchesError("no records for game_uid %s" % (uid,))
    for game in games[uid]:
        if game.session_start == start:
            return game
    raise MatchesError("no game of game_uid %s starts at %s" % (uid, start))


def select_latest(matches_path):
    """(GameKey, Game) for the separable game with the latest session start: the game just played. One read of the file."""
    games, _, _ = _scan(matches_path)
    found = [(parse_utc(game.session_start), uid, game) for uid, uid_games in games.items() for game in uid_games]
    if not found:
        raise MatchesError("no separable game in the matches file")
    _, uid, game = max(found, key=lambda item: item[0])
    return GameKey(uid, game.session_start), game


def judge_selected(game):
    """(verdict, reason) for a Game from select_game or select_latest."""
    if game.fault:
        return INVALID, game.fault
    return _judge_records(game.records)


def judge_game(matches_path, game_key):
    """(verdict, reason) for one game: VALID (natural end), CENSORED (a seat undecided) or INVALID (see the module rules)."""
    try:
        game = select_game(matches_path, game_key)
    except MatchesError as exc:
        return INVALID, str(exc)
    return judge_selected(game)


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
