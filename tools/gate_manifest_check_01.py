#!/usr/bin/env python3
"""GATE-MANIFEST-CHECK-01: refuse a combined stack that is missing a reviewed item.

Read-only. It runs git read commands only (rev-parse, merge-base --is-ancestor,
rev-list, diff-tree, ls-tree). No build, no checkout, no writes.

Manifest (UTF-8 text):
    # comment; blank lines are ignored
    <TASK> <reviewed-sha>
    equivalent: <sha> tree-verified by <seat> <ref>      (optional, directly after its task line)

A row passes when its own reviewed SHA is in the stack tip history. Otherwise its equivalent
line must name a commit that carries that reviewed change: the same changed paths, and the
same mode, object type and object at each of them. Verification is always on, and no other
commit on the tip is ever used in place of the named one. A named equivalent that is not in
the tip history is a gap unless --accept-off-tip-equivalent TASK names its item (repeatable).

Exit codes: 0 every item passes; 1 gaps, listed on stderr; 2 manifest, usage or git-state
error; 3 invalid UTF-8 in the manifest or in git output. A git failure is never read as a
negative answer: only rev-parse rc 1 (not found) and merge-base --is-ancestor rc 1 (not an
ancestor) are; any other git failure is exit 2.
"""
import argparse
import re
import subprocess
import sys

ENTRY_RE = re.compile(r"^([A-Za-z0-9_.-]+)\s+([0-9a-fA-F]{7,40})$")
EQUIV_RE = re.compile(r"^equivalent:\s+([0-9a-fA-F]{7,40})\s+tree-verified\s+by\s+(\S+)\s+(\S+)$")

EXIT_OK, EXIT_GAPS, EXIT_ERROR, EXIT_ENCODING = 0, 1, 2, 3


class GateError(Exception):
    """A manifest, usage or git-state problem (exit 2), not a gap."""


class EncodingError(GateError):
    """Bytes that are not valid UTF-8, from the manifest or from git output (exit 3)."""


class Entry:
    def __init__(self, task, sha, line_no):
        self.task = task
        self.sha = sha
        self.line_no = line_no
        self.equiv = None  # (sha, seat, ref) once an equivalent line follows


def decode_utf8(data, source):
    try:
        return data.decode("utf-8")
    except UnicodeDecodeError as error:
        raise EncodingError(f"{source} is not valid UTF-8 (at byte {error.start}); refusing") from None


def printable(text):
    """ASCII-safe console text: non-ASCII is escaped, so printing never raises."""
    return text.encode("ascii", "backslashreplace").decode("ascii")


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
    """Run one read-only git command. Returns (returncode, stdout, stderr); stdout must be UTF-8."""
    proc = subprocess.run(["git", "-C", repo, *args], capture_output=True)
    out = decode_utf8(proc.stdout, f"git {' '.join(args)} output")
    err = proc.stderr.decode("utf-8", errors="replace")
    return proc.returncode, out, err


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

    Compares the named equivalent with the reviewed SHA it claims to match, never with any
    other commit. The caller has already checked that the equivalent is in the tip history
    or was accepted by name."""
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


def check(repo, tip, entries, accept_off_tip=frozenset()):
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
        reason = verify_equivalence(repo, sha, equiv_sha)
        if reason is not None:
            gaps.append(f"{entry.task}: {reason}")
            continue
        where = "OFF-TIP, ACCEPTED by flag" if off_tip else "on the tip"
        notes.append(f"{entry.task}: {sha[:9]} equivalent {equiv_sha[:9]} {where}, "
                     f"tree-verified against {sha[:9]} (claimed by {entry.equiv[1]} {entry.equiv[2]})")
    return gaps, notes


def main(argv=None):
    parser = argparse.ArgumentParser(description="Check that every reviewed item in a gate manifest is in the stack tip history.")
    parser.add_argument("--manifest", required=True, help="manifest file (see the module docstring)")
    parser.add_argument("--tip", required=True, help="stack tip: a ref or a SHA")
    parser.add_argument("--repo", default=".", help="git repository to read (default: current directory)")
    parser.add_argument("--verify-equivalence", action="store_true",
                        help="accepted for compatibility only: equivalence is always verified")
    parser.add_argument("--accept-off-tip-equivalent", action="append", default=[], metavar="TASK",
                        help="accept an equivalent commit that is not in the tip history, for the named item only (repeatable)")
    args = parser.parse_args(argv)
    try:
        with open(args.manifest, "rb") as handle:
            text = decode_utf8(handle.read(), f"manifest {args.manifest}")
        entries = parse_manifest(text)
        gaps, notes = check(args.repo, args.tip, entries, frozenset(args.accept_off_tip_equivalent))
    except EncodingError as error:
        print(printable(f"gate-manifest: {error}"), file=sys.stderr)
        return EXIT_ENCODING
    except (GateError, OSError) as error:
        print(printable(f"gate-manifest: {error}"), file=sys.stderr)
        return EXIT_ERROR
    for note in notes:
        print(printable(f"ok   {note}"))
    for gap in gaps:
        print(printable(f"GAP  {gap}"), file=sys.stderr)
    if gaps:
        print(printable(f"gate-manifest: {len(gaps)} gap(s) at {args.tip}: refuse the combined suite"), file=sys.stderr)
        return EXIT_GAPS
    print(printable(f"gate-manifest: all {len(entries)} item(s) present at {args.tip}"))
    return EXIT_OK


if __name__ == "__main__":
    sys.exit(main())
