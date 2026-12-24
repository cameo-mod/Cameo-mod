"""Test helper (A04): a real fitter step needs the game receipt of ONE valid game. receipt_for() writes that receipt from the
records' own game_id and seq, next to the first exposure file, and returns its path. Exposure-only runs are --dry-run only."""
import hashlib
import itertools
import json
import os
from pathlib import Path

_counter = itertools.count(1)


def receipt_for(paths):
    game = seq = None
    for path in paths:
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                if line.strip():
                    rec = json.loads(line)
                    game, seq = rec.get("game_id"), rec.get("seq")
                    break
        if game is not None:
            break
    path = os.path.join(os.path.dirname(os.path.abspath(paths[0])), "receipt_%d.json" % next(_counter))
    with open(path, "w", encoding="utf-8", newline="\n") as handle:
        json.dump({"receipt": "learn_all_game", "version": 1, "game_id": game, "seq": seq}, handle)
    return path


def promotion_args(candidate, accepted):
    def sha(path, missing):
        try:
            return hashlib.sha256(Path(path).read_bytes()).hexdigest()
        except FileNotFoundError:
            return missing

    return ["--candidate", candidate, "--accepted", accepted,
            "--approved-candidate-sha256", sha(candidate, "0" * 64),
            "--approved-parent-sha256", sha(accepted, "absent")]
