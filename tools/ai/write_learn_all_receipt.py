"""Post-game receipt writer for learn_all (LEARN_ALL_GAME_RECEIPT_SCHEMA_02; Orchestrator 2026-11-30; spec _02 change 1).

write_receipt(logs_dir, game_key=None) judges ONE game with learn_all_game_validity.judge_game first.
- game_key = (game_uid, session_start). None = the latest game in the folder: the separable game with the latest session start
  (the game just played). list_games() orders by uid first appearance, so the latest game is picked by its time, not its position.
- Other games in the folder are ignored, not refused (the Logs folder is cumulative).
- INVALID: nothing is written (exit 2).
- VALID or CENSORED: <logs_dir>/learn_all_receipt.json = {"receipt": "learn_all_game", "version": 1, "game_id": game_uid, "seq": seq}.
  The receipt holds exactly these four fields (fit_learn_all.py load_receipt refuses any other), so the chosen key is printed,
  not stored. seq = the exposure seq (learn_all_exposure_<uid>.jsonl: every record carries one same non-negative integer) or else
  the unix seconds of the game's end (its last recorded_utc).
- One receipt = one game: a different receipt already at the path is refused (exit 5); an identical one is a no-op (exit 0).
- The writer never runs the fitter (fit_learn_all.py --receipt). The post-game step makes that one call.

Exit codes: 0 written or already identical; 2 INVALID (nothing written); 5 refused: a missing or inseparable key, unreadable or
bad exposure, a bad game_id, or a different receipt already present.
"""

import argparse
import json
import os
import re
import sys
from datetime import datetime, timezone

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import learn_all_game_validity as judge  # noqa: E402

GAME_ID = re.compile(r"^[A-Za-z0-9_.\-]+\Z")  # fit_learn_all.py GAME_ID
RECEIPT = "learn_all_receipt.json"
KIND = "learn_all_game"
VERSION = 1
EPOCH = datetime(1970, 1, 1, tzinfo=timezone.utc)


class Refused(Exception):
    """The writer will not write: the message says why."""


def latest_game_key(matches_path):
    """The separable game with the latest session start, as a GameKey. Raises MatchesError when there is none."""
    keys = judge.list_games(matches_path)
    if not keys:
        raise judge.MatchesError("no separable game in the matches file")
    return max(keys, key=lambda key: judge.parse_utc(key.session_start))


def _exposure_seq(logs_dir, game_uid):
    path = os.path.join(logs_dir, "learn_all_exposure_%s.jsonl" % game_uid)
    if not os.path.exists(path):
        return None
    try:
        with open(path, "rb") as handle:
            lines = [line for line in handle.read().split(b"\n") if line.strip()]
    except OSError as exc:
        raise Refused("exposure file unreadable: %s" % (exc.strerror or exc))
    if not lines:
        return None
    seqs = set()
    for number, raw in enumerate(lines, start=1):
        try:
            record = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, ValueError):
            raise Refused("exposure line %d is not JSON" % number)
        seq = record.get("seq") if isinstance(record, dict) else None
        if not isinstance(seq, int) or isinstance(seq, bool) or seq < 0:
            raise Refused("exposure line %d has no non-negative integer seq" % number)
        seqs.add(seq)
    if len(seqs) != 1:
        raise Refused("exposure records carry %d different seq values" % len(seqs))
    return seqs.pop()


def _end_seconds(records):
    last = max(judge.parse_utc(record["recorded_utc"]) for record in records)
    return int((last - EPOCH).total_seconds())


def write_receipt(logs_dir, game_key=None):
    """(exit_code, message) for one game. Nothing is written unless the game is VALID or CENSORED."""
    matches = os.path.join(logs_dir, judge.MATCHES_NAME)
    chosen = game_key is None
    try:
        key = tuple(latest_game_key(matches)) if chosen else tuple(game_key)
        records = judge.select_game(matches, key)
    except judge.MatchesError as exc:
        return 5, "refused: %s" % exc
    verdict, reason = judge.judge_game(matches, key)
    if verdict == judge.INVALID:
        return 2, "INVALID, nothing written: %s" % reason
    game_uid = key[0]
    where = "latest game in the folder: game_uid %s session %s" % key if chosen else "game_uid %s session %s" % key
    try:
        if not GAME_ID.match(game_uid):
            raise Refused("game_id %r is not [A-Za-z0-9_.-]+" % (game_uid,))
        seq = _exposure_seq(logs_dir, game_uid)
        if seq is None:
            seq = _end_seconds(records)
        text = json.dumps({"receipt": KIND, "version": VERSION, "game_id": game_uid, "seq": seq}) + "\n"
        path = os.path.join(logs_dir, RECEIPT)
        if os.path.exists(path):
            with open(path, "r", encoding="utf-8") as handle:
                if handle.read() == text:
                    return 0, "%s: identical receipt already present (%s, seq %d)" % (verdict, where, seq)
            raise Refused("%s holds a different receipt (one receipt = one game); not overwritten" % path)
        temp = path + ".tmp"
        with open(temp, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
        os.replace(temp, path)
    except (Refused, judge.MatchesError, OSError, ValueError) as exc:
        return 5, "refused: %s" % exc
    return 0, "%s: receipt written %s (%s, seq %d)" % (verdict, path, where, seq)


def main(argv=None):
    parser = argparse.ArgumentParser(description="Write the learn_all receipt for one judged game (no fitter run).")
    parser.add_argument("logs_dir", help="the attempt's Logs folder (holds cameo-ai-matches.jsonl)")
    parser.add_argument("--game-key", nargs=2, metavar=("GAME_UID", "SESSION_START"),
                        help="the game to judge; omitted = the latest game in the folder")
    args = parser.parse_args(argv)
    code, message = write_receipt(args.logs_dir, tuple(args.game_key) if args.game_key else None)
    print(message)
    return code


if __name__ == "__main__":
    sys.exit(main())
