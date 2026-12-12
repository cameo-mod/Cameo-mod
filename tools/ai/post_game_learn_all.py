"""Post-game step for learn_all: judge and write one game's receipt, fit it, and retire the receipt only after the fitter exits 0.

Order (Orchestrator ruling; reviewer Workhorse):
  1. write_learn_all_receipt.py <logs_dir> [--game-key GAME_UID SESSION_START]
     Judges the game and writes learn_all_receipt.json. INVALID (2) or refused (5) stops the step: nothing is fitted.
  2. fit_learn_all.py --receipt <logs_dir>/learn_all_receipt.json --exposures <this game's exposure file> [--snapshot PATH] [--dry-run]
  3. write_learn_all_receipt.py <logs_dir> --retire
     Renames the receipt to learn_all_receipt.<game_id>.<seq>.json. Runs only when step 2 exited 0 and this is not a dry run.

A failed fit leaves learn_all_receipt.json in place, so the next game is refused (exit 5) until someone looks. That is deliberate.

Exit code: the code of the step that stopped the run; 0 when the game is fitted and retired (or fitted in a dry run).
run is injectable (the tests pass a fake), so the order is checked without starting a process.
"""

import argparse
import json
import os
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
WRITER = os.path.join(HERE, "write_learn_all_receipt.py")
FITTER = os.path.join(HERE, "fit_learn_all.py")
RECEIPT = "learn_all_receipt.json"


def run_process(args):
    """Run one step as a child python process; its output goes to this process's output."""
    return subprocess.call([sys.executable] + args)


def game_exposure(logs_dir, game_id):
    return os.path.join(logs_dir, "learn_all_exposure_%s.jsonl" % game_id)


def receipt_game_id(receipt_path):
    """The game_id of the receipt the writer just wrote. Raises ValueError when it cannot be read."""
    with open(receipt_path, "r", encoding="utf-8") as handle:
        data = json.loads(handle.read())
    if not isinstance(data, dict) or not isinstance(data.get("game_id"), str):
        raise ValueError("%s has no game_id" % receipt_path)
    return data["game_id"]


def post_game(logs_dir, game_key, run, snapshot=None, dry_run=False):
    """Return the exit code of the step that stopped the run (0 when the game is fitted and retired, or fitted in a dry run)."""
    receipt = os.path.join(logs_dir, RECEIPT)

    write_args = [WRITER, logs_dir]
    if game_key:
        write_args += ["--game-key", game_key[0], game_key[1]]
    code = run(write_args)
    if code != 0:
        return code

    try:
        game_id = receipt_game_id(receipt)
    except (OSError, ValueError) as exc:
        print("post-game: cannot read the receipt after the writer step: %s" % exc)
        return 5

    fit_args = [FITTER, "--receipt", receipt, "--exposures", game_exposure(logs_dir, game_id)]
    if snapshot:
        fit_args += ["--snapshot", snapshot]
    if dry_run:
        fit_args.append("--dry-run")
    code = run(fit_args)
    if code != 0:
        return code

    if dry_run:
        return 0
    return run([WRITER, logs_dir, "--retire"])


def main(argv=None, run=run_process):
    parser = argparse.ArgumentParser(description="learn_all post-game step: write the receipt, fit it, retire it on success.")
    parser.add_argument("logs_dir", help="the attempt's Logs folder (holds cameo-ai-matches.jsonl)")
    parser.add_argument("--game-key", nargs=2, metavar=("GAME_UID", "SESSION_START"),
                        help="the game to judge; omitted = the latest game in the folder")
    parser.add_argument("--snapshot", help="passed to fit_learn_all.py")
    parser.add_argument("--dry-run", action="store_true", help="fit without writing; the receipt is not retired")
    args = parser.parse_args(argv)
    return post_game(args.logs_dir, tuple(args.game_key) if args.game_key else None, run, args.snapshot, args.dry_run)


if __name__ == "__main__":
    sys.exit(main())
