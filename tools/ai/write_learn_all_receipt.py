"""Post-game receipt writer for learn_all (LEARN_ALL_GAME_RECEIPT_SCHEMA_02; Orchestrator 2026-11-30; spec _02 change 1;
Workhorse F1 + N1 successor).

write_receipt(logs_dir, game_key=None) judges ONE game with learn_all_game_validity first.
- game_key = (game_uid, session_start). None = the latest game in the folder: the separable game with the latest session start
  (the game just played), picked by its time, not its position in the file.
- Other games in the folder are ignored, not refused (the Logs folder is cumulative).
- Default caveat: the latest game is the latest game that WROTE a record. Records are written only at GameOver, so a game that
  was quit or crashed before GameOver, or a loaded save, writes nothing and the default may name an OLDER game. A runner should
  pass --game-key. An older game already fitted is an idempotent replay (same game_id and seq), not a second apply.
- INVALID (a game rule, or a damaged line next to the game): nothing is written, exit 2.
- VALID or CENSORED: <logs_dir>/learn_all_receipt.json = {"receipt": "learn_all_game", "version": 1, "game_id": game_uid, "seq": seq}.
  The receipt holds exactly these four fields (fit_learn_all.py load_receipt refuses any other), so the chosen key is printed,
  not stored. seq = the exposure seq (learn_all_exposure_<uid>.jsonl: every record carries one same non-negative integer) or else
  the unix seconds of the game's end (its last recorded_utc).
- One receipt at a time: a different receipt at the generic path is refused (exit 5); an identical one is a no-op (exit 0).
- retire_receipt(logs_dir), CLI --retire: renames the generic receipt to learn_all_receipt.<game_id>.<seq>.json, so the folder
  keeps one receipt per game. The post-game step runs it ONLY after fit_learn_all.py --receipt exits 0 on that receipt.
- The writer never runs the fitter. The post-game step makes that call, then the retire call.

Exit codes:
  0 written, already identical, or retired;
  2 INVALID: the game (or a damaged line next to it) fails the judge; nothing written;
  5 refused: no readable matches file (missing, unreadable, empty, or no record), a missing or inseparable key, a bad exposure,
    a bad game_id, a different receipt already at the generic path, nothing to retire, or a retire target holding other bytes.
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
RETIRED = "learn_all_receipt.%s.%d.json"
KIND = "learn_all_game"
VERSION = 1
FIELDS = {"receipt", "version", "game_id", "seq"}
EPOCH = datetime(1970, 1, 1, tzinfo=timezone.utc)


class Refused(Exception):
    """The writer will not write: the message says why."""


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
        if chosen:
            key, game = judge.select_latest(matches)
        else:
            key = tuple(game_key)
            game = judge.select_game(matches, key)
    except judge.MatchesError as exc:
        return 5, "refused: %s" % exc
    verdict, reason = judge.judge_selected(game)
    if verdict == judge.INVALID:
        return 2, "INVALID, nothing written: %s" % reason
    game_uid = key[0]
    where = "latest game in the folder: game_uid %s session %s" % key if chosen else "game_uid %s session %s" % key
    try:
        if not GAME_ID.match(game_uid):
            raise Refused("game_id %r is not [A-Za-z0-9_.-]+" % (game_uid,))
        seq = _exposure_seq(logs_dir, game_uid)
        if seq is None:
            seq = _end_seconds(game.records)
        text = json.dumps({"receipt": KIND, "version": VERSION, "game_id": game_uid, "seq": seq}) + "\n"
        path = os.path.join(logs_dir, RECEIPT)
        if os.path.exists(path):
            with open(path, "r", encoding="utf-8") as handle:
                if handle.read() == text:
                    return 0, "%s: identical receipt already present (%s, seq %d)" % (verdict, where, seq)
            raise Refused("%s holds a different receipt (one receipt at a time; retire it after the fitter); not overwritten" % path)
        temp = path + ".tmp"
        with open(temp, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
        os.replace(temp, path)
    except (Refused, judge.MatchesError, OSError, ValueError) as exc:
        return 5, "refused: %s" % exc
    return 0, "%s: receipt written %s (%s, seq %d)" % (verdict, path, where, seq)


def retire_receipt(logs_dir):
    """(exit_code, message): rename the generic receipt to learn_all_receipt.<game_id>.<seq>.json. Run only after the
    fitter exits 0 on that receipt, so the folder keeps one receipt per game and the next game can be written."""
    path = os.path.join(logs_dir, RECEIPT)
    target = None
    try:
        if not os.path.exists(path):
            raise Refused("no %s to retire" % RECEIPT)
        with open(path, "r", encoding="utf-8") as handle:
            text = handle.read()
        data = json.loads(text)
        if not isinstance(data, dict) or set(data) != FIELDS:
            raise Refused("%s does not hold exactly the four receipt fields" % path)
        if data["receipt"] != KIND or type(data["version"]) is not int or data["version"] != VERSION:
            raise Refused("%s is not a %s version %d receipt" % (path, KIND, VERSION))
        game_id, seq = data["game_id"], data["seq"]
        if not isinstance(game_id, str) or not GAME_ID.match(game_id):
            raise Refused("game_id %r is not [A-Za-z0-9_.-]+" % (game_id,))
        if not isinstance(seq, int) or isinstance(seq, bool) or seq < 0:
            raise Refused("seq %r is not a non-negative integer" % (seq,))
        target = os.path.join(logs_dir, RETIRED % (game_id, seq))
        if os.path.exists(target):
            with open(target, "r", encoding="utf-8") as handle:
                if handle.read() != text:
                    raise Refused("%s already holds a different receipt; not overwritten" % target)
            os.remove(path)
            return 0, "retired %s (identical %s already present)" % (path, target)
        os.replace(path, target)
    except (Refused, OSError, ValueError) as exc:
        return 5, "refused: %s" % exc
    return 0, "retired %s -> %s" % (path, target)


def main(argv=None):
    parser = argparse.ArgumentParser(description="Write the learn_all receipt for one judged game (no fitter run), or retire it.")
    parser.add_argument("logs_dir", help="the attempt's Logs folder (holds cameo-ai-matches.jsonl)")
    parser.add_argument("--game-key", nargs=2, metavar=("GAME_UID", "SESSION_START"),
                        help="the game to judge; omitted = the latest game in the folder")
    parser.add_argument("--retire", action="store_true",
                        help="rename learn_all_receipt.json to learn_all_receipt.<game_id>.<seq>.json; run only after the fitter exits 0")
    args = parser.parse_args(argv)
    if args.retire:
        code, message = retire_receipt(args.logs_dir)
    else:
        code, message = write_receipt(args.logs_dir, tuple(args.game_key) if args.game_key else None)
    print(message)
    return code


if __name__ == "__main__":
    sys.exit(main())
