#!/usr/bin/env python3
"""GATE-MANIFEST-CHECK-01: refuse a combined stack that is missing a reviewed item.

Read-only. It runs git read commands only (rev-parse, merge-base --is-ancestor,
rev-list, diff-tree, ls-tree). No build, no checkout, no writes.

Manifest (UTF-8 text):
    # comment; blank lines are ignored
    <TASK> <reviewed-sha>
    equivalent: <sha> tree-verified by <seat> <ref>      (optional, directly after its task line)

An equivalent commit must be in the tip history, unless --accept-off-tip-equivalent TASK names
its item (repeatable). --verify-equivalence also checks,
by tree comparison, that it carries the reviewed change: the same changed paths, and the
same mode, object type and object at each of them.

Exit codes: 0 every item is in the tip history, or has an equivalent line whose commit is
in the tip history (and, with --verify-equivalence, matches the reviewed change); 1 gaps,
listed on stderr; 2 manifest, usage or git-state error. Any git failure other than a plain
"not found" (rev-parse) or "not an ancestor" (merge-base, rc 1) answer is exit 2.
"""
import argparse
import re
import subprocess
import sys

ENTRY_RE = re.compile(r"^([A-Za-z0-9_.-]+)\s+([0-9a-fA-F]{7,40})$")
EQUIV_RE = re.compile(r"^equivalent:\s+([0-9a-fA-F]{7,40})\s+tree-verified\s+by\s+(\S+)\s+(\S+)$")


class GateError(Exception):
    """A manifest, usage or git-state problem (exit 2), not a gap."""


class Entry:
    def __init__(self, task, sha, line_no):
        self.task = task
        self.sha = sha
        self.line_no = line_no
        self.equiv = None  # (sha, seat, ref) once an equivalent line follows


def parse_manifest(text):
    entries = []
    seen = set()
    for line_no, raw in enumerate(text.splitlines(), 1):
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("equivalent:"):
            match = EQUIV_RE.match(line)
            if match is None:
                raise GateError(f"line {line_no}: malformed equivalent line")
            if not entries or entries[-1].equiv is not None:
                raise GateError(f"line {line_no}: equivalent line must directly follow its task line")
            entries[-1].equiv = (match.group(1), match.group(2), match.group(3))
            continue
        match = ENTRY_RE.match(line)
        if match is None:
            raise GateError(f"line {line_no}: expected '<TASK> <sha>'")
        task = match.group(1)
        if task in seen:
            raise GateError(f"line {line_no}: duplicate task {task}")
        seen.add(task)
        entries.append(Entry(task, match.group(2), line_no))
    if not entries:
        raise GateError("manifest has no items")
    return entries


def git(repo, *args):
    """Run one read-only git command. Returns (returncode, stdout, stderr)."""
    proc = subprocess.run(["git", "-C", repo, *args], capture_output=True, text=True)
    return proc.returncode, proc.stdout, proc.stderr


def git_or_fail(repo, *args):
    rc, out, err = git(repo, *args)
    if rc != 0:
        raise GateError(f"git {' '.join(args)} failed (rc {rc}): {err.strip() or 'no message'}")
    return out


def resolve(repo, ref):
    """Full commit SHA for ref, or None when git reports it not found (rc 1). Other failures raise."""
    rc, out, err = git(repo, "rev-parse", "--verify", "-q", ref + "^{commit}")
    if rc == 0 and out.strip():
        return out.strip()
    if rc == 1:
        return None
    raise GateError(f"cannot resolve {ref} (rc {rc}): {err.strip() or 'no message'}")


def is_ancestor(repo, ancestor, descendant):
    """True/False for rc 0/1 of merge-base --is-ancestor; any other rc is a git failure."""
    rc, _, err = git(repo, "merge-base", "--is-ancestor", ancestor, descendant)
    if rc == 0:
        return True
    if rc == 1:
        return False
    raise GateError(f"merge-base --is-ancestor failed (rc {rc}): {err.strip() or 'no message'}")


def parent_count(repo, commit):
    return len(git_or_fail(repo, "rev-list", "--parents", "-n", "1", commit).split()) - 1


def changed_paths(repo, commit):
    out = git_or_fail(repo, "diff-tree", "--root", "--no-commit-id", "--name-only", "-r", "-z", commit)
    return sorted(path for path in out.split("\0") if path)


def tree_entry(repo, commit, path):
    """(mode, object type, object) of path at commit, or None when the path is absent there."""
    out = git_or_fail(repo, "ls-tree", "-z", commit, "--", path)
    if not out:
        return None
    meta = out.split("\0")[0].split("\t", 1)[0]
    mode, kind, obj = meta.split(" ")
    return (mode, kind, obj)


def verify_equivalence(repo, reviewed, equivalent):
    """None when the equivalent commit carries the reviewed change; otherwise the reason.

    The caller has already checked that the equivalent commit is in the tip history."""
    if parent_count(repo, reviewed) > 1:
        return f"{reviewed[:9]} is a merge commit; name the reviewed non-merge commit"
    if parent_count(repo, equivalent) > 1:
        return f"equivalent {equivalent[:9]} is a merge commit"
    reviewed_paths = changed_paths(repo, reviewed)
    if reviewed_paths != changed_paths(repo, equivalent):
        return f"equivalent {equivalent[:9]} changes other paths than {reviewed[:9]}"
    for path in reviewed_paths:
        if tree_entry(repo, reviewed, path) != tree_entry(repo, equivalent, path):
            return f"equivalent {equivalent[:9]} differs from {reviewed[:9]} at {path} (mode, type or object)"
    return None


def check(repo, tip, entries, verify_equiv, accept_off_tip=frozenset()):
    rc, _, _ = git(repo, "rev-parse", "--git-dir")
    if rc != 0:
        raise GateError(f"not a git repository: {repo}")
    tip_sha = resolve(repo, tip)
    if tip_sha is None:
        raise GateError(f"tip does not resolve to a commit: {tip}")
    unknown = sorted(set(accept_off_tip) - {entry.task for entry in entries})
    if unknown:
        raise GateError("--accept-off-tip-equivalent names no manifest item: " + ", ".join(unknown))
    gaps, notes = [], []
    for entry in entries:
        sha = resolve(repo, entry.sha)
        if sha is None:
            gaps.append(f"{entry.task}: {entry.sha} does not resolve to a commit in this repo")
            continue
        if is_ancestor(repo, sha, tip_sha):
            notes.append(f"{entry.task}: {sha[:9]} is in the tip history")
            continue
        if entry.equiv is None:
            gaps.append(f"{entry.task}: {sha[:9]} is not in the tip history and has no equivalent line")
            continue
        equiv_sha = resolve(repo, entry.equiv[0])
        if equiv_sha is None:
            gaps.append(f"{entry.task}: equivalent {entry.equiv[0]} does not resolve to a commit")
            continue
        off_tip = not is_ancestor(repo, equiv_sha, tip_sha)
        if off_tip and entry.task not in accept_off_tip:
            gaps.append(f"{entry.task}: equivalent {equiv_sha[:9]} is not in the tip history "
                        f"(accept it only with --accept-off-tip-equivalent {entry.task})")
            continue
        where = "OFF-TIP, ACCEPTED by flag" if off_tip else "on the tip"
        if not verify_equiv:
            notes.append(f"{entry.task}: {sha[:9]} not in tip history; equivalent {equiv_sha[:9]} {where}, "
                         f"claimed by {entry.equiv[1]} {entry.equiv[2]} (UNVERIFIED: run with --verify-equivalence)")
            continue
        reason = verify_equivalence(repo, sha, equiv_sha)
        if reason is None:
            notes.append(f"{entry.task}: {sha[:9]} equivalent {equiv_sha[:9]} {where}, tree-verified")
        else:
            gaps.append(f"{entry.task}: {reason}")
    return gaps, notes


def main(argv=None):
    parser = argparse.ArgumentParser(description="Check that every reviewed item in a gate manifest is in the stack tip history.")
    parser.add_argument("--manifest", required=True, help="manifest file (see the module docstring)")
    parser.add_argument("--tip", required=True, help="stack tip: a ref or a SHA")
    parser.add_argument("--repo", default=".", help="git repository to read (default: current directory)")
    parser.add_argument("--verify-equivalence", action="store_true",
                        help="check each equivalent line by tree comparison instead of only its place on the tip")
    parser.add_argument("--accept-off-tip-equivalent", action="append", default=[], metavar="TASK",
                        help="accept an equivalent commit that is not in the tip history, for the named item only (repeatable)")
    args = parser.parse_args(argv)
    try:
        with open(args.manifest, encoding="utf-8") as handle:
            entries = parse_manifest(handle.read())
        gaps, notes = check(args.repo, args.tip, entries, args.verify_equivalence,
                        frozenset(args.accept_off_tip_equivalent))
    except (GateError, OSError) as error:
        print(f"gate-manifest: {error}", file=sys.stderr)
        return 2
    for note in notes:
        print(f"ok   {note}")
    for gap in gaps:
        print(f"GAP  {gap}", file=sys.stderr)
    if gaps:
        print(f"gate-manifest: {len(gaps)} gap(s) at {args.tip}: refuse the combined suite", file=sys.stderr)
        return 1
    print(f"gate-manifest: all {len(entries)} item(s) present at {args.tip}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
