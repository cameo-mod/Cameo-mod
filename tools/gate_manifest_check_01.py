#!/usr/bin/env python3
"""GATE-MANIFEST-CHECK-01: refuse a combined stack that is missing a reviewed item.

Read-only. It runs git read commands only (rev-parse, merge-base --is-ancestor, rev-list,
diff, diff-tree, patch-id). No build, no checkout, no writes.

Manifest (UTF-8 text):
    # comment; blank lines are ignored
    <TASK> <reviewed-sha>
    equivalent: <sha> tree-verified by <seat> <ref>      (optional, directly after its task line)

The word "tree-verified" stays in the manifest syntax; the check itself is by patch-id.

One rule. A row PASSES when either
  (a) its reviewed SHA is an ancestor of the stack tip, or
  (b) it names an equivalent SHA that is an ancestor of the tip, and `git patch-id --stable`
      of the full diff of the reviewed commit equals that of the named commit. The full diff
      is taken against the first parent (against the empty tree for a root commit), so a merge
      is compared by everything it brings in, computed the same way on both sides.
Anything else is a gap: no named equivalent, a named equivalent that is not in the tip history,
a patch-id mismatch, or an empty diff. No inference from trees, and no off-tip exception.

Exit codes: 0 every row passes; 1 gaps, listed on stderr (refuse the combined suite); 2 manifest,
usage or git-state error, including any git failure; 3 invalid UTF-8 in the manifest or in git output.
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


def git_raw(repo, args, stdin=None):
    """Run one read-only git command. Returns (returncode, stdout bytes, stderr text)."""
    proc = subprocess.run(["git", "-C", repo, *args], input=stdin, capture_output=True)
    return proc.returncode, proc.stdout, proc.stderr.decode("utf-8", errors="replace")


def git(repo, *args):
    """Run one read-only git command whose stdout is text (SHAs, counts). Returns (returncode, stdout, stderr)."""
    rc, out, err = git_raw(repo, args)
    return rc, decode_utf8(out, f"git {' '.join(args)} output"), err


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


def first_parent(repo, commit):
    parts = git_or_fail(repo, "rev-list", "--parents", "-n", "1", commit).split()
    return parts[1] if len(parts) > 1 else None


def full_diff(repo, commit):
    """The full diff of commit against its first parent (the empty tree for a root commit), as raw bytes."""
    parent = first_parent(repo, commit)
    if parent is None:
        args = ["diff-tree", "-p", "--root", "--no-commit-id", "--no-ext-diff", "--no-textconv", "--no-color", commit]
    else:
        args = ["diff", "--no-ext-diff", "--no-textconv", "--no-color", parent, commit]
    rc, out, err = git_raw(repo, args)
    if rc != 0:
        raise GateError(f"git {args[0]} of {commit[:9]} failed (rc {rc}): {err.strip() or 'no message'}")
    return out


def patch_id(repo, commit):
    """git patch-id --stable of the full diff of commit, or None when that diff is empty."""
    diff = full_diff(repo, commit)
    if not diff.strip():
        return None
    rc, out, err = git_raw(repo, ["patch-id", "--stable"], stdin=diff)
    if rc != 0:
        raise GateError(f"git patch-id of {commit[:9]} failed (rc {rc}): {err.strip() or 'no message'}")
    fields = decode_utf8(out, "git patch-id output").split()
    if not fields:
        raise GateError(f"git patch-id of {commit[:9]} printed no id")
    return fields[0]


def check(repo, tip, entries):
    rc, _, _ = git(repo, "rev-parse", "--git-dir")
    if rc != 0:
        raise GateError(f"not a git repository: {repo}")
    tip_sha = resolve(repo, tip)
    if tip_sha is None:
        raise GateError(f"tip does not resolve to a commit: {tip}")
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
            gaps.append(f"{entry.task}: {sha[:9]} is not in the tip history and names no equivalent on the tip")
            continue
        equiv_sha = resolve(repo, entry.equiv[0])
        if equiv_sha is None:
            gaps.append(f"{entry.task}: named equivalent {entry.equiv[0]} does not resolve to a commit")
            continue
        if not is_ancestor(repo, equiv_sha, tip_sha):
            gaps.append(f"{entry.task}: named equivalent {equiv_sha[:9]} is not in the tip history")
            continue
        mine = patch_id(repo, sha)
        theirs = patch_id(repo, equiv_sha)
        if mine is None or theirs is None:
            gaps.append(f"{entry.task}: empty diff; nothing to compare {sha[:9]} with {equiv_sha[:9]}")
            continue
        if mine != theirs:
            gaps.append(f"{entry.task}: patch-id of {equiv_sha[:9]} ({theirs[:12]}) differs from "
                        f"{sha[:9]} ({mine[:12]})")
            continue
        notes.append(f"{entry.task}: {sha[:9]} equivalent {equiv_sha[:9]} on the tip, same patch-id {mine[:12]}")
    return gaps, notes


def main(argv=None):
    parser = argparse.ArgumentParser(description="Check that every reviewed item in a gate manifest is in the stack tip history.")
    parser.add_argument("--manifest", required=True, help="manifest file (see the module docstring)")
    parser.add_argument("--tip", required=True, help="stack tip: a ref or a SHA")
    parser.add_argument("--repo", default=".", help="git repository to read (default: current directory)")
    parser.add_argument("--verify-equivalence", action="store_true",
                        help="accepted for compatibility only: a named equivalent is always checked by patch-id")
    args = parser.parse_args(argv)
    try:
        with open(args.manifest, "rb") as handle:
            text = decode_utf8(handle.read(), f"manifest {args.manifest}")
        entries = parse_manifest(text)
        gaps, notes = check(args.repo, args.tip, entries)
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
