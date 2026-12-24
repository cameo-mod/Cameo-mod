"""M9.06 H1. The legacy post-game wrapper is closed to training.

This entry point has no trusted launch plan or terminal evidence. Neither
an explicit game key nor a four-field receipt proves strict admission.
The archive tools remain separate. Only a reviewed job runner may connect
strict admission to fitting and recovery. Never retry by selecting latest.
"""

import argparse
import sys

# Keep the historical file naming contract for archive callers.
RECEIPT = "learn_all_receipt.json"
EXPOSURE_NAME = "learn_all_exposure_%s.jsonl"
REFUSED = 5


def _hold():
    print("post-game: refused legacy workflow (no verified admission job). "
          "Preserve the pending receipt and original evidence for review.", file=sys.stderr)
    return REFUSED


def recover_pending(logs_dir, run, snapshot=None, dry_run=False):
    """Retain the old call signature. Never infer authorization from a pending file."""
    return _hold()


def post_game(logs_dir, game_key, run, snapshot=None, dry_run=False):
    """Refuse before selecting a game, touching files or invoking any callback."""
    return _hold()


def main(argv=None, run=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("logs_dir")
    parser.add_argument("--game-key", nargs=2, metavar=("GAME_UID", "SESSION_START"))
    parser.add_argument("--snapshot")
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args(argv)
    return post_game(args.logs_dir, args.game_key, run, args.snapshot, args.dry_run)


if __name__ == "__main__":
    sys.exit(main())
