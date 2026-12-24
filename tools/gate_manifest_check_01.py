#!/usr/bin/env python3
"""GATE-MANIFEST-CHECK-01: refuse a combined stack that is missing a reviewed item.

Read-only in the repository: it runs git read commands only (rev-parse, merge-base --is-ancestor,
rev-list, diff, diff-tree, patch-id, and apply against an index). It writes temporary index files in
the system temp directory, never in the repository. --receipt writes one report file where asked.

Manifest (UTF-8 text):
    # comment; blank lines are ignored
    <TASK> <reviewed-sha>
    equivalent: <sha> tree-verified by <seat> <ref>     (optional, directly after its task line)
    overlaps: <sha> [<sha> ...]                         (optional, directly after its task line)
    deferred: <sha>                                     (standalone; a CONDITIONAL inventory row left out)

Expected inventory (--expected-inventory, required). It must contain exactly one table, whose header
is exactly | Group | Item | Reviewed tip SHA | Review |. A file without it fails (no table), a second
such table fails, and any other table fails as unrelated. Every SHA token in that table's Reviewed tip
SHA column is one expected row. A row whose Review starts with CONDITIONAL may be absent from the
manifest only when the manifest marks it deferred. The manifest rows must match the inventory exactly:
a missing, extra or duplicate row fails. An inventory row with no SHA is an error.
A standalone inventory line "overlap: <R> by <X>" declares an overlap (see below).

Row rule. A row PASSES when either
  (a) its reviewed SHA is an ancestor of the stack tip, or
  (b) it names an equivalent SHA that is an ancestor of the tip, and git patch-id --stable of the
      full diff of the reviewed commit equals that of the named commit.
The full diff is taken against the first parent (against the empty tree for a root commit).

Survival. A passing row's own diff (against its first parent) must still reverse-apply cleanly on
the tip tree. If it does not, the row fails unless every overlap is legitimate. A legitimate overlap
of row R by row X needs all of:
  (a) the inventory declares "overlap: R by X" and the manifest row R also names X in its overlaps line;
  (b) X descends from R (merge-base --is-ancestor R X);
  (c) X is a row of this manifest, and X is not a revert of R (patch-id of X differs from the
      patch-id of R's reversed diff);
  (d) chain: on a scratch index holding the tip tree, X's diff reverse-applies, and then R's diff
      reverse-applies to that result.
Anything else fails (fail closed).

A declared overlap is a reviewed exception, not proof of survival. The control is that it is declared
in the independent inventory and X is itself a reviewed row. The tool prints every declared overlap with
the number of R's hunks that do not reverse-apply on the tip, in the output and in the --receipt file.

Anything else is a gap: no named equivalent, a named equivalent that is not in the tip history, a
patch-id mismatch, an empty diff, a survival failure without a legitimate overlap, or an inventory
mismatch.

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
OVERLAP_DECL_RE = re.compile(r"^overlap:\s+([0-9a-fA-F]{7,40})\s+by\s+([0-9a-fA-F]{7,40})$")
SHA_TOKEN_RE = re.compile(r"\b[0-9a-fA-F]{7,40}\b")
TARGET_HEADER = ["Group", "Item", "Reviewed tip SHA", "Review"]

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
    """(rows, overlap declarations). Exactly one table, the target table; any other table fails."""
    rows, overlap_lines = [], []
    targets = 0
    in_table = False
    expect_separator = False
    for line_no, raw in enumerate(text.splitlines(), 1):
        line = raw.strip()
        if not line.startswith("|"):
            in_table, expect_separator = False, False  # a markdown table ends at its first non-table line
            if line.startswith("overlap:"):
                match = OVERLAP_DECL_RE.match(line)
                if match is None:
                    raise GateError(f"expected inventory line {line_no}: malformed overlap line "
                                    f"(expected 'overlap: <R> by <X>')")
                overlap_lines.append((match.group(1), match.group(2), line_no))
            continue
        cells = [cell.strip() for cell in line.strip("|").split("|")]
        if not in_table:
            if cells != TARGET_HEADER:
                raise GateError(f"expected inventory line {line_no}: unrelated table (header "
                                f"{' | '.join(cells)}); only the Group | Item | Reviewed tip SHA | Review table is allowed")
            targets += 1
            if targets > 1:
                raise GateError(f"expected inventory line {line_no}: a second target table; "
                                f"the inventory must have exactly one")
            in_table, expect_separator = True, True
            continue
        if expect_separator:
            expect_separator = False
            if not all(set(cell) <= set("-: ") for cell in cells):
                raise GateError(f"expected inventory line {line_no}: the target table needs a separator row "
                                f"after its header")
            continue
        if cells == TARGET_HEADER:
            raise GateError(f"expected inventory line {line_no}: a second target table; "
                            f"the inventory must have exactly one")
        if len(cells) != 4:
            raise GateError(f"expected inventory line {line_no}: a target row needs 4 cells, found {len(cells)}")
        item, sha_cell, review = cells[1], cells[2], cells[3]
        tokens = [token for token in SHA_TOKEN_RE.findall(sha_cell) if any(ch.isdigit() for ch in token)]
        if not tokens:
            raise GateError(f"inventory line {line_no}: no reviewed SHA for {item!r}; the inventory must name one")
        conditional = review.upper().startswith("CONDITIONAL")
        for token in tokens:
            rows.append(InventoryRow(token, item, conditional, line_no))
    if targets == 0:
        raise GateError("expected inventory has no table with the header | Group | Item | Reviewed tip SHA | Review |")
    if not rows:
        raise GateError("expected inventory has no rows")
    return rows, overlap_lines


def resolve_declarations(repo, overlap_lines):
    """The declared overlaps as a set of (R, X) full SHAs. A declaration that does not resolve is exit 2."""
    declared = set()
    for r_text, x_text, line_no in overlap_lines:
        r_sha = resolve(repo, r_text)
        x_sha = resolve(repo, x_text)
        if r_sha is None or x_sha is None:
            raise GateError(f"expected inventory line {line_no}: overlap {r_text} by {x_text} does not resolve")
        if r_sha == x_sha:
            raise GateError(f"expected inventory line {line_no}: a row cannot overlap itself")
        declared.add((r_sha, x_sha))
    return declared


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


def patch_id_of(repo, diff, label):
    """git patch-id --stable of diff bytes, or None when the diff is empty."""
    if not diff.strip():
        return None
    rc, out, err = git_raw(repo, ["patch-id", "--stable"], stdin=diff)
    if rc != 0:
        raise GateError(f"git patch-id of {label} failed (rc {rc}): {err.strip() or 'no message'}")
    fields = decode_utf8(out, "git patch-id output").split()
    if not fields:
        raise GateError(f"git patch-id of {label} printed no id")
    return fields[0]


def patch_id(repo, commit):
    """git patch-id --stable of the full diff of commit, or None when that diff is empty."""
    return patch_id_of(repo, full_diff(repo, commit), commit[:9])


def reverse_patch_id(repo, commit):
    """patch-id of the reversed full diff of commit (the change undone), or None when that diff is empty."""
    parent = first_parent(repo, commit)
    # Git -R swaps the source/destination prefixes as well as the content.
    # Swap the requested prefixes first so the reversed patch still uses the
    # canonical a/... b/... headers used by a forward revert's patch-id.
    common = ["--no-ext-diff", "--no-textconv", "--no-color",
              "--src-prefix=b/", "--dst-prefix=a/"]
    if parent is None:
        args = ["diff-tree", "-R", "-p", "--root", "--no-commit-id", *common, commit]
    else:
        args = ["diff", "-R", *common, parent, commit]
    rc, out, err = git_raw(repo, args)
    if rc != 0:
        raise GateError(f"git {args[0]} -R of {commit[:9]} failed (rc {rc}): {err.strip() or 'no message'}")
    return patch_id_of(repo, out, f"reverse of {commit[:9]}")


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


def hunk_units(diff):
    """Split a git diff into units: one per hunk, each carrying its file header. A file section with no
    hunks (binary, mode-only, rename-only) is one unit."""
    sections = []  # [header lines, [hunk line lists]]
    for line in diff.splitlines(keepends=True):
        if line.startswith(b"diff --git "):
            sections.append([[line], []])
            continue
        if not sections:
            sections.append([[], []])
        header, hunks = sections[-1]
        if line.startswith(b"@@"):
            hunks.append([line])
        elif hunks:
            hunks[-1].append(line)
        else:
            header.append(line)
    units = []
    for header, hunks in sections:
        if hunks:
            units.extend(b"".join(header + hunk) for hunk in hunks)
        else:
            units.append(b"".join(header))
    return units


def overlapped_hunks(repo, index_file, row):
    """(overlapped, total): the hunks of row's own diff that do not reverse-apply on the tip index."""
    units = hunk_units(full_diff(repo, row, binary=True))
    overlapped = 0
    for unit in units:
        rc, _, err = git_raw(repo, ["apply", "--cached", "--reverse", "--check"], stdin=unit, index_file=index_file)
        if rc == 0:
            continue
        if rc == 1:
            overlapped += 1
            continue
        raise GateError(f"git apply --reverse --check of a hunk of {row[:9]} failed (rc {rc}): "
                        f"{err.strip() or 'no message'}")
    return overlapped, len(units)


def overlap_chain_reason(repo, tip_sha, overlap, row):
    """None when the chain holds: on a scratch index of the tip, reverse-apply the overlap's diff,
    then the row's diff on that result. Otherwise the reason."""
    patch_x = full_diff(repo, overlap, binary=True)
    patch_r = full_diff(repo, row, binary=True)
    if not patch_x.strip() or not patch_r.strip():
        return "an empty diff in the chain"
    with tempfile.TemporaryDirectory(prefix="gate_manifest_chain_") as scratch:
        index_file = os.path.join(scratch, "index")
        read_tip_index(repo, tip_sha, index_file)
        rc, _, err = git_raw(repo, ["apply", "--cached", "--reverse"], stdin=patch_x, index_file=index_file)
        if rc == 1:
            return f"{overlap[:9]} does not reverse-apply on the tip"
        if rc != 0:
            raise GateError(f"git apply --reverse of {overlap[:9]} failed (rc {rc}): {err.strip() or 'no message'}")
        rc, _, err = git_raw(repo, ["apply", "--cached", "--reverse", "--check"], stdin=patch_r, index_file=index_file)
        if rc == 0:
            return None
        if rc == 1:
            return f"{row[:9]} does not reverse-apply after {overlap[:9]} is reversed"
        raise GateError(f"git apply --reverse --check of {row[:9]} failed (rc {rc}): {err.strip() or 'no message'}")


def check_row(repo, tip_sha, entry, rows, index_file, declared):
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
        return False, f"{entry.task}: {reason}; no overlap named"
    for text in entry.overlaps:
        other = resolve(repo, text)
        if other is None:
            return False, f"{entry.task}: overlap {text} does not resolve to a commit"
        if (sha, other) not in declared:
            return False, (f"{entry.task}: undeclared overlap {other[:9]} (the inventory must say "
                           f"'overlap: {sha[:9]} by {other[:9]}')")
        if other == sha or other not in rows:
            return False, f"{entry.task}: overlap {other[:9]} is not a row of this manifest"
        if not is_ancestor(repo, sha, other):
            return False, f"{entry.task}: overlap {other[:9]} does not descend from {sha[:9]}"
        mine = patch_id(repo, other)
        undone = reverse_patch_id(repo, sha)
        if mine is None or undone is None:
            return False, f"{entry.task}: empty diff in the overlap of {other[:9]}"
        if mine == undone:
            return False, f"{entry.task}: overlap {other[:9]} is a revert of {sha[:9]}; refused"
        chain = overlap_chain_reason(repo, tip_sha, other, sha)
        if chain is not None:
            return False, f"{entry.task}: overlap {other[:9]} fails the chain check: {chain}"
    return True, f"{entry.task}: {sha[:9]} {proof}; survival via overlap chain checked for {', '.join(entry.overlaps)}"


def check(repo, tip, manifest, declared=frozenset()):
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
            ok, text = check_row(repo, tip_sha, entry, rows, index_file, declared)
            (notes if ok else gaps).append(text)
        notes.append(f"declared overlaps: {len(declared)}")
        for r_sha, x_sha in sorted(declared):
            overlapped, total = overlapped_hunks(repo, index_file, r_sha)
            if overlapped == 0:
                notes.append(f"UNUSED overlap declaration: {r_sha[:9]} by {x_sha[:9]}: 0 of {total} hunk(s) of "
                             f"{r_sha[:9]} do not reverse-apply on the tip; the row survives without it, so the "
                             f"declaration is stale (a reviewed exception, not proof of survival)")
                continue
            notes.append(f"overlap declared: {r_sha[:9]} by {x_sha[:9]}: {overlapped} of {total} hunk(s) of "
                         f"{r_sha[:9]} do not reverse-apply on the tip (a reviewed exception, not proof of survival)")
    return gaps, notes


def check_inventory(repo, manifest, inventory, declared):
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
    for r_sha, x_sha in sorted(declared):
        if r_sha not in expected or x_sha not in expected:
            gaps.append(f"overlap declaration {r_sha[:9]} by {x_sha[:9]} names a SHA that is not an inventory row")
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
    notes.append(f"inventory: {len(expected)} expected, {len(present)} present, {len(deferred)} deferred, "
                 f"{len(declared)} overlap declaration(s)")
    return gaps, notes


def main(argv=None):
    parser = argparse.ArgumentParser(
        description=("Check that a gate manifest matches the expected inventory and that every row is in the stack tip. "
                     "A declared overlap (inventory line 'overlap: R by X') is a reviewed exception, "
                     "not proof of survival; every declared overlap is printed with its overlapping hunks."))
    parser.add_argument("--manifest", required=True, help="manifest file (see the module docstring)")
    parser.add_argument("--expected-inventory", required=True,
                        help="the pinned expected inventory (markdown table); the manifest rows must match it exactly")
    parser.add_argument("--tip", required=True, help="stack tip: a ref or a SHA")
    parser.add_argument("--repo", default=".", help="git repository to read (default: current directory)")
    parser.add_argument("--receipt", metavar="PATH",
                        help="also write the report (ok lines, GAP lines, verdict) to PATH; PATH must not exist "
                             "(it is created exclusively and never overwritten); written on exit 0 or 1")
    parser.add_argument("--verify-equivalence", action="store_true",
                        help="accepted for compatibility only: a named equivalent is always checked by patch-id")
    args = parser.parse_args(argv)
    if args.receipt:
        receipt_path = os.path.normcase(os.path.abspath(args.receipt))
        inputs = {os.path.normcase(os.path.abspath(args.manifest)),
                  os.path.normcase(os.path.abspath(args.expected_inventory))}
        if receipt_path in inputs:
            print(printable(f"gate-manifest: --receipt {args.receipt} is an input file (manifest or expected "
                            f"inventory); refusing to write over it"), file=sys.stderr)
            return EXIT_ERROR
    try:
        with open(args.manifest, "rb") as handle:
            manifest = parse_manifest(decode_utf8(handle.read(), f"manifest {args.manifest}"))
        with open(args.expected_inventory, "rb") as handle:
            inventory, overlap_lines = parse_inventory(
                decode_utf8(handle.read(), f"expected inventory {args.expected_inventory}"))
        declared = resolve_declarations(args.repo, overlap_lines)
        gaps, notes = check(args.repo, args.tip, manifest, declared)
        inv_gaps, inv_notes = check_inventory(args.repo, manifest, inventory, declared)
    except EncodingError as error:
        print(printable(f"gate-manifest: {error}"), file=sys.stderr)
        return EXIT_ENCODING
    except (GateError, OSError) as error:
        print(printable(f"gate-manifest: {error}"), file=sys.stderr)
        return EXIT_ERROR
    gaps += inv_gaps
    notes += inv_notes
    report = [printable(f"ok   {note}") for note in notes]
    problems = [printable(f"GAP  {gap}") for gap in gaps]
    if gaps:
        verdict = printable(f"gate-manifest: {len(gaps)} gap(s) at {args.tip}: refuse the combined suite")
    else:
        verdict = printable(f"gate-manifest: all {len(manifest.entries)} item(s) present at {args.tip}")
    for line in report:
        print(line)
    for line in problems:
        print(line, file=sys.stderr)
    print(verdict, file=sys.stderr if gaps else sys.stdout)
    if args.receipt:
        try:
            with open(args.receipt, "x", encoding="utf-8") as handle:
                handle.write("\n".join(report + problems + [verdict]) + "\n")
        except FileExistsError:
            print(printable(f"gate-manifest: receipt {args.receipt} already exists; refusing to overwrite evidence "
                            f"(choose a new file name)"), file=sys.stderr)
            return EXIT_ERROR
        except OSError as error:
            print(printable(f"gate-manifest: cannot write receipt: {error}"), file=sys.stderr)
            return EXIT_ERROR
    return EXIT_GAPS if gaps else EXIT_OK


if __name__ == "__main__":
    sys.exit(main())
