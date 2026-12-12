#!/usr/bin/env python3
"""GATE-MANIFEST-CHECK-01: refuse a combined stack that is missing a reviewed item.

Read-only in the repository: it runs git read commands only (rev-parse, merge-base --is-ancestor,
rev-list, diff, diff-tree, patch-id, and apply --check against an index). It writes one temporary
index file in the system temp directory, never in the repository.

Manifest (UTF-8 text):
    # comment; blank lines are ignored
    <TASK> <reviewed-sha>
    equivalent: <sha> tree-verified by <seat> <ref>     (optional, directly after its task line)
    overlaps: <sha> [<sha> ...]                         (optional, directly after its task line)
    deferred: <sha>                                     (standalone; a CONDITIONAL inventory row left out)

Expected inventory (--expected-inventory, required): the pinned markdown table with the columns
Group | Item | Reviewed tip SHA | Review. Every SHA token in the Reviewed tip SHA column is one
expected row. A row whose Review starts with CONDITIONAL may be absent from the manifest only when
the manifest marks it deferred. The manifest rows must match the inventory exactly: a missing,
extra or duplicate row fails. An inventory row with no SHA is an error.

Row rule. A row PASSES when either
  (a) its reviewed SHA is an ancestor of the stack tip, or
  (b) it names an equivalent SHA that is an ancestor of the tip, and git patch-id --stable of the
      full diff of the reviewed commit equals that of the named commit.
The full diff is taken against the first parent (against the empty tree for a root commit).

Survival. A passing row's own diff (against its first parent) must still reverse-apply cleanly on
the tip tree. If it does not, the row fails unless `overlaps:` names the SHA(s) of rows of this
manifest that overlap it.

Anything else is a gap: no named equivalent, a named equivalent that is not in the tip history, a
patch-id mismatch, an empty diff, a survival failure without a valid overlap, or an inventory mismatch.

Exit codes: 0 every row passes and the inventory matches; 1 gaps, listed on stderr (refuse the
combined suite); 2 manifest, inventory, usage or git-state error, including any git failure; 3 invalid
UTF-8 in the manifest, the inventory or git output.
"""
import argparse
import os
import re
import subprocess
import sys
import tempfile

ENTRY_RE = re.compile(r"^([A-Za-z0-9_.-]+)\s+([0-9a-fA-F]{7,40})$")
EQUIV_RE = re.compile(r"^equivalent:\s+([0-9a-fA-F]{7,40})\s+tree-verified\s+by\s+(\S+)\s+(\S+)$")
OVERLAPS_RE = re.compile(r"^overlaps:\s+([0-9a-fA-F]{7,40}(?:\s+[0-9a-fA-F]{7,40})*)$")
DEFERRED_RE = re.compile(r"^deferred:\s+([0-9a-fA-F]{7,40})$")
SHA_TOKEN_RE = re.compile(r"\b[0-9a-fA-F]{7,40}\b")

EXIT_OK, EXIT_GAPS, EXIT_ERROR, EXIT_ENCODING = 0, 1, 2, 3


class GateError(Exception):
    """A manifest, inventory, usage or git-state problem (exit 2), not a gap."""


class EncodingError(GateError):
    """Bytes that are not valid UTF-8, from the manifest, the inventory or git output (exit 3)."""


class Entry:
    def __init__(self, task, sha, line_no):
        self.task = task
        self.sha = sha
        self.line_no = line_no
        self.equiv = None      # (sha, seat, ref) from an equivalent line
        self.overlaps = None   # [sha, ...] from an overlaps line
        self.full = None       # full commit SHA, resolved by check()


class Manifest:
    def __init__(self, entries, deferred):
        self.entries = entries
        self.deferred = deferred  # [(sha text, line number), ...]


class InventoryRow:
    def __init__(self, sha, item, conditional, line_no):
        self.sha = sha
        self.item = item
        self.conditional = conditional
        self.line_no = line_no


def decode_utf8(data, source):
    try:
        return data.decode("utf-8")
    except UnicodeDecodeError as error:
        raise EncodingError(f"{source} is not valid UTF-8 (at byte {error.start}); refusing") from None


def printable(text):
    """ASCII-safe console text: non-ASCII is escaped, so printing never raises."""
    return text.encode("ascii", "backslashreplace").decode("ascii")


def parse_manifest(text):
    entries, deferred, seen = [], [], set()
    current = None
    for line_no, raw in enumerate(text.splitlines(), 1):
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("equivalent:"):
            match = EQUIV_RE.match(line)
            if match is None:
                raise GateError(f"line {line_no}: malformed equivalent line")
            if current is None:
                raise GateError(f"line {line_no}: equivalent line must directly follow its task line")
            if current.equiv is not None:
                raise GateError(f"line {line_no}: {current.task} already has an equivalent line")
            current.equiv = (match.group(1), match.group(2), match.group(3))
            continue
        if line.startswith("overlaps:"):
            match = OVERLAPS_RE.match(line)
            if match is None:
                raise GateError(f"line {line_no}: malformed overlaps line (one or more SHAs)")
            if current is None:
                raise GateError(f"line {line_no}: overlaps line must directly follow its task line")
            if current.overlaps is not None:
                raise GateError(f"line {line_no}: {current.task} already has an overlaps line")
            current.overlaps = match.group(1).split()
            continue
        if line.startswith("deferred:"):
            match = DEFERRED_RE.match(line)
            if match is None:
                raise GateError(f"line {line_no}: malformed deferred line (one SHA)")
            deferred.append((match.group(1), line_no))
            current = None
            continue
        match = ENTRY_RE.match(line)
        if match is None:
            raise GateError(f"line {line_no}: expected '<TASK> <sha>'")
        task = match.group(1)
        if task in seen:
            raise GateError(f"line {line_no}: duplicate task {task}")
        seen.add(task)
        current = Entry(task, match.group(2), line_no)
        entries.append(current)
    if not entries:
        raise GateError("manifest has no items")
    return Manifest(entries, deferred)


def parse_inventory(text):
    rows = []
    for line_no, raw in enumerate(text.splitlines(), 1):
        line = raw.strip()
        if not line.startswith("|"):
            continue
        cells = [cell.strip() for cell in line.strip("|").split("|")]
        if len(cells) < 4:
            continue
        if all(set(cell) <= set("-: ") for cell in cells) or cells[2] == "Reviewed tip SHA":
            continue  # separator or header row
        item, sha_cell, review = cells[1], cells[2], cells[3]
        tokens = [token for token in SHA_TOKEN_RE.findall(sha_cell) if any(ch.isdigit() for ch in token)]
        if not tokens:
            raise GateError(f"inventory line {line_no}: no reviewed SHA for {item!r}; the inventory must name one")
        conditional = review.upper().startswith("CONDITIONAL")
        for token in tokens:
            rows.append(InventoryRow(token, item, conditional, line_no))
    if not rows:
        raise GateError("expected inventory has no rows")
    return rows


def git_raw(repo, args, stdin=None, index_file=None):
    """Run one read-only git command. Returns (returncode, stdout bytes, stderr text)."""
    env = None
    if index_file is not None:
        env = dict(os.environ, GIT_INDEX_FILE=index_file)
    proc = subprocess.run(["git", "-C", repo, *args], input=stdin, capture_output=True, env=env)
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


def full_diff(repo, commit, binary=False):
    """The full diff of commit against its first parent (the empty tree for a root commit), as raw bytes."""
    parent = first_parent(repo, commit)
    common = ["--no-ext-diff", "--no-textconv", "--no-color"]
    if binary:
        common.append("--binary")
    if parent is None:
        args = ["diff-tree", "-p", "--root", "--no-commit-id", *common, commit]
    else:
        args = ["diff", *common, parent, commit]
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


def read_tip_index(repo, tip_sha, index_file):
    """Load the tip tree into a scratch index file (outside the repository)."""
    rc, _, err = git_raw(repo, ["read-tree", tip_sha], index_file=index_file)
    if rc != 0:
        raise GateError(f"git read-tree of {tip_sha[:9]} into a scratch index failed (rc {rc}): "
                        f"{err.strip() or 'no message'}")


def survives_on_tip(repo, index_file, commit):
    """None when the commit's own diff reverse-applies cleanly on the tip tree; otherwise the reason."""
    patch = full_diff(repo, commit, binary=True)
    if not patch.strip():
        return f"{commit[:9]} has an empty diff"
    rc, _, err = git_raw(repo, ["apply", "--cached", "--reverse", "--check"], stdin=patch, index_file=index_file)
    if rc == 0:
        return None
    if rc == 1:
        return f"{commit[:9]} does not reverse-apply on the tip tree (overwritten or reverted)"
    raise GateError(f"git apply --reverse --check of {commit[:9]} failed (rc {rc}): {err.strip() or 'no message'}")


def check_row(repo, tip_sha, entry, rows, index_file):
    """(True, note) when the row passes, else (False, gap). rows maps full SHA -> task for the manifest rows."""
    if entry.full is None:
        return False, f"{entry.task}: {entry.sha} does not resolve to a commit in this repo"
    sha = entry.full
    if is_ancestor(repo, sha, tip_sha):
        proof = "is in the tip history"
    else:
        if entry.equiv is None:
            return False, f"{entry.task}: {sha[:9]} is not in the tip history and names no equivalent on the tip"
        equiv_sha = resolve(repo, entry.equiv[0])
        if equiv_sha is None:
            return False, f"{entry.task}: named equivalent {entry.equiv[0]} does not resolve to a commit"
        if not is_ancestor(repo, equiv_sha, tip_sha):
            return False, f"{entry.task}: named equivalent {equiv_sha[:9]} is not in the tip history"
        mine = patch_id(repo, sha)
        theirs = patch_id(repo, equiv_sha)
        if mine is None or theirs is None:
            return False, f"{entry.task}: empty diff; nothing to compare {sha[:9]} with {equiv_sha[:9]}"
        if mine != theirs:
            return False, (f"{entry.task}: patch-id of {equiv_sha[:9]} ({theirs[:12]}) differs from "
                           f"{sha[:9]} ({mine[:12]})")
        proof = f"equivalent {equiv_sha[:9]} on the tip, same patch-id {mine[:12]}"
    reason = survives_on_tip(repo, index_file, sha)
    if reason is None:
        return True, f"{entry.task}: {sha[:9]} {proof}; survives on the tip"
    if entry.overlaps is None:
        return False, f"{entry.task}: {reason}; name the overlapping row(s) with an overlaps: line"
    for text in entry.overlaps:
        other = resolve(repo, text)
        if other is None or other == sha or other not in rows:
            return False, f"{entry.task}: overlapping {text} is not a row of this manifest"
    return True, f"{entry.task}: {sha[:9]} {proof}; survival overlapped by rows {', '.join(entry.overlaps)}"


def check(repo, tip, manifest):
    rc, _, _ = git(repo, "rev-parse", "--git-dir")
    if rc != 0:
        raise GateError(f"not a git repository: {repo}")
    tip_sha = resolve(repo, tip)
    if tip_sha is None:
        raise GateError(f"tip does not resolve to a commit: {tip}")
    for entry in manifest.entries:
        entry.full = resolve(repo, entry.sha)
    rows = {entry.full: entry.task for entry in manifest.entries if entry.full is not None}
    gaps, notes = [], []
    with tempfile.TemporaryDirectory(prefix="gate_manifest_index_") as scratch:
        index_file = os.path.join(scratch, "index")
        read_tip_index(repo, tip_sha, index_file)
        for entry in manifest.entries:
            ok, text = check_row(repo, tip_sha, entry, rows, index_file)
            (notes if ok else gaps).append(text)
    return gaps, notes


def check_inventory(repo, manifest, inventory):
    gaps, notes = [], []
    expected = {}  # full SHA -> InventoryRow
    for row in inventory:
        full = resolve(repo, row.sha)
        if full is None:
            gaps.append(f"inventory {row.sha} ({row.item}) does not resolve to a commit in this repo")
            continue
        if full in expected:
            raise GateError(f"expected inventory names {full[:9]} twice ({expected[full].item}, {row.item})")
        expected[full] = row
    present = {}  # full SHA -> task
    for entry in manifest.entries:
        if entry.full is None:
            continue  # already a gap in check()
        if entry.full in present:
            gaps.append(f"duplicate row: {entry.task} and {present[entry.full]} both name {entry.full[:9]}")
            continue
        present[entry.full] = entry.task
        if entry.full not in expected:
            gaps.append(f"extra row: {entry.task} {entry.full[:9]} is not in the expected inventory")
    deferred = {}  # full SHA -> item
    for text, line_no in manifest.deferred:
        full = resolve(repo, text)
        if full is None or full not in expected:
            gaps.append(f"deferred {text} (line {line_no}) names no inventory row")
            continue
        row = expected[full]
        if not row.conditional:
            gaps.append(f"deferred {text} ({row.item}) is not CONDITIONAL in the inventory")
        if full in present:
            gaps.append(f"deferred {text} ({row.item}) is also a manifest row")
        if full in deferred:
            gaps.append(f"deferred {text} ({row.item}) is listed twice")
        deferred[full] = row.item
    for full, row in expected.items():
        if full in present or full in deferred:
            continue
        if row.conditional:
            gaps.append(f"missing row: {row.item} {full[:9]} is CONDITIONAL and not marked deferred")
        else:
            gaps.append(f"missing row: {row.item} {full[:9]}")
    notes.append(f"inventory: {len(expected)} expected, {len(present)} present, {len(deferred)} deferred")
    return gaps, notes


def main(argv=None):
    parser = argparse.ArgumentParser(description="Check that a gate manifest matches the expected inventory and that every row is in the stack tip.")
    parser.add_argument("--manifest", required=True, help="manifest file (see the module docstring)")
    parser.add_argument("--expected-inventory", required=True,
                        help="the pinned expected inventory (markdown table); the manifest rows must match it exactly")
    parser.add_argument("--tip", required=True, help="stack tip: a ref or a SHA")
    parser.add_argument("--repo", default=".", help="git repository to read (default: current directory)")
    parser.add_argument("--verify-equivalence", action="store_true",
                        help="accepted for compatibility only: a named equivalent is always checked by patch-id")
    args = parser.parse_args(argv)
    try:
        with open(args.manifest, "rb") as handle:
            manifest = parse_manifest(decode_utf8(handle.read(), f"manifest {args.manifest}"))
        with open(args.expected_inventory, "rb") as handle:
            inventory = parse_inventory(decode_utf8(handle.read(), f"expected inventory {args.expected_inventory}"))
        gaps, notes = check(args.repo, args.tip, manifest)
        inv_gaps, inv_notes = check_inventory(args.repo, manifest, inventory)
    except EncodingError as error:
        print(printable(f"gate-manifest: {error}"), file=sys.stderr)
        return EXIT_ENCODING
    except (GateError, OSError) as error:
        print(printable(f"gate-manifest: {error}"), file=sys.stderr)
        return EXIT_ERROR
    gaps += inv_gaps
    notes += inv_notes
    for note in notes:
        print(printable(f"ok   {note}"))
    for gap in gaps:
        print(printable(f"GAP  {gap}"), file=sys.stderr)
    if gaps:
        print(printable(f"gate-manifest: {len(gaps)} gap(s) at {args.tip}: refuse the combined suite"), file=sys.stderr)
        return EXIT_GAPS
    print(printable(f"gate-manifest: all {len(manifest.entries)} item(s) present at {args.tip}"))
    return EXIT_OK


if __name__ == "__main__":
    sys.exit(main())
