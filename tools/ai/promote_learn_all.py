#!/usr/bin/env python3
"""LEARN-ALL-02 P1c-2: snapshot PROMOTION. Moves a fitted candidate snapshot into the ACCEPTED one (the file the release reads) after the gates below.

The DEV fitter (fit_learn_all.py --snapshot <work file>) steps a working snapshot after every DEV game. The release build reads only the accepted file
(mods/cameo/ai/learned/learn_all.yaml). Promotion is the one explicit step between them. Nothing here learns, resets or edits a value: it only decides whether the
candidate may replace the accepted file, and replaces it atomically.

Gates (each failure leaves the accepted file untouched; exit code in brackets):
  [2] the candidate (or an existing accepted file) is not a valid snapshot (parse_text_strict: version, ranges, no duplicates, LastSeq == max Games seq, no orphan Applied keys);
  [3] the candidate would LOSE history: every game, applied key and knob of the accepted snapshot must still be in the candidate, and LastSeq may not go down (never reset);
      LEARN_COUNCIL step 1 (Parse rule): every additive key counts as history too, so the schema Version may not go down and every opaque entry the accepted snapshot
      carries (an unknown top-level entry or an unknown knob child of a newer version) must still be in the candidate;
      LEARN_COUNCIL step 5a: the v2 keys too: every MapW@ key, the Champion entry and the FeatureContract entry must stay; FeatureContract may change only
      while the accepted snapshot holds no MapW key;
  [4] nothing new: the candidate is byte-identical to the accepted file, or holds no knob at all (an empty snapshot never replaces a learned one);
  [6] the candidate or accepted parent bytes differ from the operator-approved SHA-256 pins;
  [5] PR-6 (LEARN_COUNCIL addendum 01 D6): a `Champion: A5` candidate needs the DEV R side file (--r-state, default learn_council_r_state.yaml next to the
      candidate) under the candidate's FeatureContract, and every (table, knob) that carries MapW must have more distinct evidence maps than d.
A missing accepted file is the one first-use case (the candidate becomes the accepted snapshot). The prior accepted file is kept next to the candidate as
learn_all.accepted.before.<LastSeq>.yaml (never overwritten) and the decision is appended to learn_all_promote.log next to the candidate.

Usage: python tools/ai/promote_learn_all.py --candidate <work>/learn_all.yaml --approved-candidate-sha256 <hash> --approved-parent-sha256 <hash-or-absent> [--accepted <snapshot>] [--dry-run]
"""
import argparse
import datetime
import hashlib
import os
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import fit_learn_all as f  # noqa: E402


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def history_loss(old, new):
    """Returns a message when `new` drops anything `old` holds, else None. Opaque entries (Parse rule) are compared by key: present, not their bytes."""
    if new.last_seq is None or (old.last_seq is not None and new.last_seq < old.last_seq):
        return "LastSeq goes down (%s -> %s)" % (old.last_seq, new.last_seq)
    if max(new.version, f.VERSION) < max(old.version, f.VERSION):
        return "the schema Version goes down (%d -> %d)" % (old.version, new.version)
    for key in sorted(old.extra):
        if key not in new.extra:
            return "opaque entry %s is missing" % key
    for game, seq in old.games.items():
        if new.games.get(game) != seq:
            return "game %s (seq %s) is missing or changed" % (game, seq)
    missing = sorted(old.applied - new.applied)
    if missing:
        return "applied key %s is missing" % missing[0]
    for personality, knobs in old.personalities.items():
        for knob, old_axes in knobs.items():
            new_axes = new.personalities.get(personality, {}).get(knob)
            if new_axes is None:
                return "knob %s of %s is missing" % (knob, personality)
            for label, old_map, new_map in (("Own", old_axes.own, new_axes.own), ("Enemy", old_axes.enemy, new_axes.enemy), ("Style", old_axes.style, new_axes.style)):
                for key in old_map:
                    if key not in new_map:
                        return "scope entry %s@%s of %s %s is missing" % (label, key, personality, knob)
            for key in sorted(old_axes.extra):
                if key not in new_axes.extra:
                    return "opaque field %s of %s %s is missing" % (key, personality, knob)
            for key in sorted(old_axes.mapw):
                if key not in new_axes.mapw:
                    return "MapW@%s of %s %s is missing" % (key, personality, knob)
    # LEARN_COUNCIL step 5a: the additive v2 keys are history too. Champion may change (A4 <-> A5 is promotion or a fix-forward rollback) but not vanish;
    # FeatureContract may not vanish, and may change only while the accepted snapshot holds no MapW key (no weight would be read against another contract).
    if old.champion is not None and new.champion is None:
        return "the Champion entry is missing"
    if old.feature_contract is not None:
        if new.feature_contract is None:
            return "the FeatureContract entry is missing"
        if new.feature_contract != old.feature_contract and old.has_mapw():
            return "FeatureContract changes (%s -> %s) while MapW weights learned under %s exist" % (old.feature_contract, new.feature_contract, old.feature_contract)
    return None


def a5_refusal(new, r_state_path):
    """PR-6 (addendum 01 D6): a Champion: A5 candidate is refused while any (table, knob) carrying MapW has at most d distinct evidence maps in the R side
    file. Returns a message, or None when the candidate is not A5 or passes."""
    if new.champion != "A5":
        return None
    import learn_council_r as lr  # lazy: the R module is needed only for an A5 candidate
    try:
        rstate = lr.load_r_state_file(r_state_path)
    except (OSError, lr.RStateError) as exc:
        return "the R side file %s is missing or unreadable (%s)" % (r_state_path, exc)
    return lr.a5_refusal(new, rstate)


def knob_count(table):
    return sum(len(k) for k in table.personalities.values())


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--candidate", required=True)
    ap.add_argument("--accepted", default=f.DEFAULT_SNAPSHOT)
    ap.add_argument("--approved-candidate-sha256", required=True)
    ap.add_argument("--approved-parent-sha256", required=True, help="approved accepted SHA-256, or absent on first use")
    ap.add_argument("--r-state", default=None, help="the DEV R side file (learn_council_r_state.yaml); read only for a Champion: A5 candidate (PR-6); default: next to the candidate")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args(argv)

    candidate_path = os.path.normpath(args.candidate)
    accepted_path = os.path.realpath(args.accepted)
    folder = os.path.dirname(os.path.abspath(candidate_path))
    log_path = os.path.join(folder, "learn_all_promote.log")

    def log(line):
        with open(log_path, "a", encoding="utf-8", newline="\n") as handle:
            handle.write("%s\t%s\n" % (datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), line))

    def refuse(code, message):
        print(message, file=sys.stderr)
        log("REFUSED exit=%d %s" % (code, message))
        return code

    if args.dry_run:
        return promote(args, candidate_path, accepted_path, folder, log, refuse)
    try:
        lock = f.acquire_lock(accepted_path + ".promote.lock", f.LOCK_WAIT_SECONDS)
    except (OSError, f.LockBusy) as exc:
        return refuse(8, "refused: cannot lock the accepted snapshot (%s)" % exc)
    try:
        return promote(args, candidate_path, accepted_path, folder, log, refuse)
    finally:
        f.release_lock(lock)


def promote(args, candidate_path, accepted_path, folder, log, refuse):
    try:
        new_bytes = Path(candidate_path).read_bytes()
        if digest(new_bytes) != args.approved_candidate_sha256.lower():
            return refuse(6, "refused: candidate SHA-256 differs from approval")
        new_text = new_bytes.decode("utf-8")
        new = f.parse_text_strict(new_text)
    except (OSError, UnicodeError, f.SnapshotError) as exc:
        return refuse(2, "refused: the candidate %s is not a valid snapshot (%s)" % (candidate_path, exc))

    old_bytes, old = None, None
    try:
        old_bytes = Path(accepted_path).read_bytes()
    except FileNotFoundError:
        pass
    except OSError as exc:
        return refuse(2, "refused: cannot read the accepted snapshot (%s)" % exc)
    parent = digest(old_bytes) if old_bytes is not None else "absent"
    if parent != args.approved_parent_sha256.lower():
        return refuse(6, "refused: accepted SHA-256 differs from the approved parent")
    if old_bytes is not None:
        try:
            old = f.parse_text_strict(old_bytes.decode("utf-8"))
        except (UnicodeError, f.SnapshotError) as exc:
            return refuse(2, "refused: the accepted snapshot %s is not valid (%s); it was left untouched" % (accepted_path, exc))

    if knob_count(new) == 0:
        return refuse(4, "refused: the candidate holds no knob (an empty snapshot never replaces a learned one)")
    if old_bytes == new_bytes:
        return refuse(4, "refused: the candidate is identical to the accepted snapshot (nothing new)")
    if old is not None:
        loss = history_loss(old, new)
        if loss is not None:
            return refuse(3, "refused: the candidate would lose accepted history (%s)" % loss)
    a5 = a5_refusal(new, args.r_state if args.r_state is not None else os.path.join(folder, "learn_council_r_state.yaml"))
    if a5 is not None:
        return refuse(5, "refused: a Champion: A5 candidate fails the evidence-map gate (%s)" % a5)

    if args.dry_run:
        print("would promote %s -> %s (LastSeq %s, %d knobs)" % (candidate_path, accepted_path, new.last_seq, knob_count(new)))
        return 0

    tmp = None
    try:
        with tempfile.NamedTemporaryFile(mode="wb", prefix=".learn_all.promote.",
                                         dir=os.path.dirname(accepted_path), delete=False) as handle:
            tmp = handle.name
            handle.write(new_bytes)
            handle.flush()
            os.fsync(handle.fileno())
        if old_bytes is not None:
            backup = os.path.join(folder, "learn_all.accepted.before.%s.yaml" % old.last_seq)
            try:
                with open(backup, "xb") as handle:
                    handle.write(old_bytes)
                    handle.flush()
                    os.fsync(handle.fileno())
            except FileExistsError:
                return refuse(3, "refused: %s already exists (a backup is never overwritten)" % backup)
        os.replace(tmp, accepted_path)
        tmp = None
    except OSError as exc:
        return refuse(2, "refused: the accepted snapshot could not be written (%s); it was left untouched" % exc)
    finally:
        if tmp is not None:
            os.unlink(tmp)
    log("PROMOTED lastseq=%s knobs=%d accepted=%s" % (new.last_seq, knob_count(new), accepted_path))
    print("promoted: LastSeq %s, %d knobs -> %s" % (new.last_seq, knob_count(new), accepted_path))
    return 0


if __name__ == "__main__":
    sys.exit(main())
