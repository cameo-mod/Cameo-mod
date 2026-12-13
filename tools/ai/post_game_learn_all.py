"""Post-game step for learn_all: finish any pending receipt, judge and write one game's receipt, fit it, and retire the receipt only after the fitter exits 0.

Order (Orchestrator rulings; reviewer Workhorse; N1(a) pending-first; N2+N3 stop lines and run log, Orchestrator 2026-12-12):
  0. Pending first: when learn_all_receipt.json is already in place, an earlier run's fit or retire did not finish.
     Steps 2 and 3 are re-run for THAT game (re-fitting an applied game is a no-op). If they still fail, the new game is NOT
     judged: the step stops and prints one line naming the pending game_id and the manual command. A dry run never recovers
     (it writes nothing); it refuses with the same line (the writer would refuse a second game too: exit 5).
  1. write_learn_all_receipt.py <logs_dir> [--game-key GAME_UID SESSION_START]
     Judges the game and writes learn_all_receipt.json. INVALID (2) or refused (5) stops the step: nothing is fitted.
  2. fit_learn_all.py --receipt <logs_dir>/learn_all_receipt.json --exposures <this game's exposure file> [--snapshot PATH] [--dry-run]
  3. write_learn_all_receipt.py <logs_dir> --retire
     Renames the receipt to learn_all_receipt.<game_id>.<seq>.json. Runs only when step 2 exited 0 and this is not a dry run.

Every early return prints one line, "post-game: stopped at <writer|fitter|retire> exit <n> game=<key>", and appends it to
<logs_dir>/learn_all_post_game.log. A run that finishes also appends one success line to that log. The log exists because the
chain runs pythonw, which drops print output; the file is the record.

A failed fit or retire leaves learn_all_receipt.json in place; the next run finishes that game first (step 0) before it judges anything new.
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
LOG = "learn_all_post_game.log"
FIT_LOG = "learn_all_fit.log"  # the fitter appends its refusals and writes here, in the exposure folder (= logs_dir)
# The writer names its exposure file the same way; tests/test_post_game_learn_all.py pins the two together.
EXPOSURE_NAME = "learn_all_exposure_%s.jsonl"


def run_process(args):
    """Run one step as a child python process; its output goes to this process's output."""
    return subprocess.call([sys.executable] + args)


def game_exposure(logs_dir, game_id):
    return os.path.join(logs_dir, EXPOSURE_NAME % game_id)


def receipt_game_id(receipt_path):
    """The game_id of the receipt the writer just wrote. Raises ValueError when it cannot be read."""
    with open(receipt_path, "r", encoding="utf-8") as handle:
        data = json.loads(handle.read())
    if not isinstance(data, dict) or not isinstance(data.get("game_id"), str):
        raise ValueError("%s has no game_id" % receipt_path)
    return data["game_id"]


def emit(logs_dir, line):
    """Print one line and append it to the run log. A log that cannot be written is reported, never hidden."""
    print(line)
    try:
        with open(os.path.join(logs_dir, LOG), "a", encoding="utf-8") as handle:
            handle.write(line + "\n")
    except OSError as exc:
        print("post-game: run log not written (%s)" % exc)
    return line


def stopped(logs_dir, step, code, key, note=""):
    """The one stop line of an early return: the step that stopped, its exit code, the game. Returns the code."""
    line = "post-game: stopped at %s exit %d game=%s" % (step, code, key)
    emit(logs_dir, line + (" " + note if note else ""))
    return code


def manual_command(logs_dir, game_id):
    """The two steps that finish a pending receipt by hand (no session_start needed)."""
    return ('manual: python "%s" --receipt "%s" --exposures "%s", then python "%s" "%s" --retire'
            % (FITTER, os.path.join(logs_dir, RECEIPT), game_exposure(logs_dir, game_id), WRITER, logs_dir))


def fitter_next_step(logs_dir, game_id, code):
    """Exit 8 (lock busy) is transient: the manual command works once the lock is free. Any other fitter code (4, 5, 6, 7)
    is a refusal that the manual command would hit again, so the line points at the fitter log instead."""
    if code == 8:
        return manual_command(logs_dir, game_id)
    return "inspect %s" % os.path.join(logs_dir, FIT_LOG)


def recover_pending(logs_dir, run, snapshot=None, dry_run=False):
    """Finish a game an earlier run left pending (its fit or its retire did not complete) before a new game is judged.

    Returns 0 when nothing is pending, or the pending game is now fitted and retired. Otherwise returns the exit code of the
    step that stopped, after one stop line that names the pending game and the manual command.
    """
    receipt = os.path.join(logs_dir, RECEIPT)
    if not os.path.exists(receipt):
        return 0
    try:
        game_id = receipt_game_id(receipt)
    except (OSError, ValueError) as exc:
        return stopped(logs_dir, "writer", 5, "unreadable",
                       "(PENDING receipt %s cannot be read: %s; new game NOT judged)" % (receipt, exc))
    if dry_run:
        return stopped(logs_dir, "writer", 5, game_id,
                       "(PENDING; a dry run writes nothing; new game NOT judged) " + manual_command(logs_dir, game_id))
    fit_args = [FITTER, "--receipt", receipt, "--exposures", game_exposure(logs_dir, game_id)]
    if snapshot:
        fit_args += ["--snapshot", snapshot]
    code = run(fit_args)
    if code != 0:
        return stopped(logs_dir, "fitter", code, game_id,
                       "(PENDING; new game NOT judged) " + fitter_next_step(logs_dir, game_id, code))
    code = run([WRITER, logs_dir, "--retire"])
    if code != 0:
        return stopped(logs_dir, "retire", code, game_id,
                       "(PENDING; new game NOT judged) " + manual_command(logs_dir, game_id))
    emit(logs_dir, "post-game: pending game %s fitted and retired first" % game_id)
    return 0


def post_game(logs_dir, game_key, run, snapshot=None, dry_run=False):
    """Return the exit code of the step that stopped the run (0 when the game is fitted and retired, or fitted in a dry run)."""
    receipt = os.path.join(logs_dir, RECEIPT)
    key = game_key[0] if game_key else "latest"

    code = recover_pending(logs_dir, run, snapshot, dry_run)
    if code != 0:
        return code

    write_args = [WRITER, logs_dir]
    if game_key:
        write_args += ["--game-key", game_key[0], game_key[1]]
    code = run(write_args)
    if code != 0:
        return stopped(logs_dir, "writer", code, key)

    try:
        game_id = receipt_game_id(receipt)
    except (OSError, ValueError) as exc:
        return stopped(logs_dir, "writer", 5, key, "(cannot read the receipt after the writer step: %s)" % exc)
    key = game_id

    fit_args = [FITTER, "--receipt", receipt, "--exposures", game_exposure(logs_dir, game_id)]
    if snapshot:
        fit_args += ["--snapshot", snapshot]
    if dry_run:
        fit_args.append("--dry-run")
    code = run(fit_args)
    if code != 0:
        return stopped(logs_dir, "fitter", code, key)

    if dry_run:
        emit(logs_dir, "post-game: dry-run fitted game=%s, not retired" % key)
        return 0
    code = run([WRITER, logs_dir, "--retire"])
    if code != 0:
        return stopped(logs_dir, "retire", code, key)
    emit(logs_dir, "post-game: done game=%s fitted and retired" % key)
    return 0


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
