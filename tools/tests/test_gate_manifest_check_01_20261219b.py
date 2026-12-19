"""Tests for tools/gate_manifest_check_01.py on a temporary git repository.

The tests create their own repository under a temp directory and never touch the
working repo. They are NOT run by Code Monkey (static only); the Leader runs them.
"""
import contextlib
import io
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
import gate_manifest_check_01 as gm  # noqa: E402

IDENT = ["-c", "user.name=gate-test", "-c", "user.email=gate-test@example.invalid"]
MISSING_SHA = "0123456789abcdef0123456789abcdef01234567"


def git(repo, *args):
    return subprocess.run(["git", "-C", str(repo), *args], check=True, capture_output=True, text=True).stdout.strip()


def inventory_table(rows):
    """rows: (sha, item, review) tuples, written in the pinned table layout."""
    lines = ["# Expected inventory (test)", "", "| Group | Item | Reviewed tip SHA | Review |", "|---|---|---|---|"]
    lines += [f"| g | {item} | {sha} | {review} |" for sha, item, review in rows]
    return "\n".join(lines) + "\n"


class GateManifestCheckTest(unittest.TestCase):
    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="gate_manifest_"))
        self.repo = self.tmp / "repo"
        self.repo.mkdir()
        git(self.repo, "init", "-q", "-b", "main")

    def tearDown(self):
        shutil.rmtree(self.tmp, ignore_errors=True)

    def commit(self, path, text, message):
        (self.repo / path).write_text(text, encoding="utf-8")
        git(self.repo, "add", path)
        git(self.repo, *IDENT, "commit", "-q", "-m", message)
        return git(self.repo, "rev-parse", "HEAD")

    def checkout_new(self, name, start):
        git(self.repo, "checkout", "-q", "-b", name, start)

    def checkout(self, name):
        git(self.repo, "checkout", "-q", name)

    def manifest_file(self, text):
        path = self.tmp / "manifest.txt"
        path.write_text(text, encoding="utf-8")
        return str(path)

    def run_main(self, manifest_text, tip, *extra, inventory=None):
        """Run main. With no inventory given, the expected inventory is the manifest's own task rows."""
        if inventory is None:
            rows = []
            for raw in manifest_text.splitlines():
                match = gm.ENTRY_RE.match(raw.strip())
                if match:
                    rows.append((match.group(2), match.group(1), "on record"))
            inventory = inventory_table(rows)
        inventory_path = self.tmp / "inventory.md"
        inventory_path.write_text(inventory, encoding="utf-8")
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
            code = gm.main(["--manifest", self.manifest_file(manifest_text),
                            "--expected-inventory", str(inventory_path),
                            "--tip", tip, "--repo", str(self.repo), *extra])
        return code, buf.getvalue()

    def equivalence_fixture(self, reviewed_text, equivalent_text, path="x.txt"):
        """A reviewed commit on side and an equivalent commit on main, both adding `path` from the same base."""
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit(path, reviewed_text, "reviewed change")
        self.checkout("main")
        equivalent = self.commit(path, equivalent_text, "equivalent change")
        return reviewed, equivalent

    def revert_fixture(self):
        """f.txt: base, then fix (adds a line), then revert (removes it again). Returns (fix, revert)."""
        self.commit("f.txt", "one\n", "base")
        fix = self.commit("f.txt", "one\nfix\n", "the fix")
        revert = self.commit("f.txt", "one\n", "later commit reverts the fix")
        return fix, revert

    # ---- row rule (a): ancestry

    def test_items_in_tip_history_pass(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        b = self.commit("b.txt", "b\n", "b")
        gaps, notes = gm.check(str(self.repo), "main", gm.parse_manifest(f"A {a}\nB {b}\n"))
        self.assertEqual(gaps, [])
        self.assertEqual(len(notes), 3)
        self.assertIn('declared overlaps: 0', notes)
        code, text = self.run_main(f"A {a}\nB {b}\n", "main")
        self.assertEqual(code, 0, text)

    def test_missing_item_without_named_equivalent_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        s = self.commit("s.txt", "s\n", "side only")
        self.checkout("main")
        code, text = self.run_main(f"S {s}\n", "main")
        self.assertEqual(code, 1, text)
        self.assertIn("S: ", text)
        self.assertIn("names no equivalent on the tip", text)
        self.assertIn("refuse the combined suite", text)

    def test_unknown_reviewed_sha_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        gaps, _ = gm.check(str(self.repo), "main", gm.parse_manifest(f"U {MISSING_SHA}\n"))
        self.assertEqual(len(gaps), 1)
        self.assertIn("does not resolve", gaps[0])

    # ---- row rule (b): a named tip-side equivalent with the same patch-id

    def test_named_equivalent_on_tip_with_same_patch_passes(self):
        reviewed, equivalent = self.equivalence_fixture("same\n", "same\n")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        gaps, notes = gm.check(str(self.repo), "main", gm.parse_manifest(text))
        self.assertEqual(gaps, [])
        self.assertTrue(any("same patch-id" in note for note in notes), notes)
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 0, out)

    def test_verify_flag_is_accepted_for_compatibility(self):
        reviewed, equivalent = self.equivalence_fixture("same\n", "same\n")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main", "--verify-equivalence")
        self.assertEqual(code, 0, out)

    def test_patch_id_mismatch_is_a_gap(self):
        reviewed, equivalent = self.equivalence_fixture("same\n", "other\n")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("patch-id", out)
        self.assertIn("differs", out)

    def test_unrelated_on_tip_commit_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit("x.txt", "same\n", "reviewed change")
        self.checkout("main")
        unrelated = self.commit("y.txt", "unrelated\n", "unrelated commit on the tip")
        text = f"X {reviewed}\nequivalent: {unrelated} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("patch-id", out)

    def test_same_result_from_a_different_parent_is_a_gap(self):
        # Both commits end with x.txt = "same", but they start from different content:
        # the diffs (-old1 +same, -old2 +same) differ, so the patch-ids differ.
        self.commit("x.txt", "old1\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit("x.txt", "same\n", "reviewed: old1 to same")
        self.checkout("main")
        self.commit("x.txt", "old2\n", "tip: x.txt moves to old2")
        equivalent = self.commit("x.txt", "same\n", "equivalent: old2 to same")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("patch-id", out)

    def test_named_equivalent_not_on_tip_is_a_gap_even_with_same_patch(self):
        # Exact fixture from Terra's review: two side branches add the same file and the tip
        # stays at their common parent. Neither change is on the tip, so the row must fail.
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side1", "main")
        one = self.commit("x.txt", "same\n", "side one adds x.txt")
        self.checkout("main")
        self.checkout_new("side2", "main")
        two = self.commit("x.txt", "same\n", "side two adds x.txt")
        self.checkout("main")
        text = f"X {one}\nequivalent: {two} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("not in the tip history", out)
        self.assertNotIn("present at", out)

    def test_named_equivalent_that_does_not_resolve_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit("x.txt", "same\n", "reviewed change")
        self.checkout("main")
        text = f"X {reviewed}\nequivalent: {MISSING_SHA} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("does not resolve", out)

    def test_empty_diff_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        git(self.repo, *IDENT, "commit", "-q", "--allow-empty", "-m", "reviewed: nothing")
        reviewed = git(self.repo, "rev-parse", "HEAD")
        self.checkout("main")
        git(self.repo, *IDENT, "commit", "-q", "--allow-empty", "-m", "equivalent: nothing")
        equivalent = git(self.repo, "rev-parse", "HEAD")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("empty diff", out)

    def test_merge_row_is_compared_with_its_first_parent(self):
        # The merge brings in only feat's a.txt relative to its first parent (work), and the
        # tip commit adds the same a.txt on top of work, so the patch-ids match.
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("work", "main")
        work = self.commit("c.txt", "c\n", "work: c")
        self.checkout_new("feat", "main")
        self.commit("a.txt", "a\n", "feat: a")
        self.checkout("work")
        tip_commit = self.commit("a.txt", "a\n", "tip: the same a on top of work")
        self.checkout_new("merged", work)
        git(self.repo, *IDENT, "merge", "-q", "--no-ff", "-m", "merge feat", "feat")
        merge = git(self.repo, "rev-parse", "HEAD")
        self.checkout("work")
        text = f"M {merge}\nequivalent: {tip_commit} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "work")
        self.assertEqual(code, 0, out)

    # ---- expected inventory (required; one target table; the manifest rows must match it exactly)

    def test_expected_inventory_is_required(self):
        self.commit("a.txt", "a\n", "a")
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
            with self.assertRaises(SystemExit) as caught:
                gm.main(["--manifest", self.manifest_file("A abcdef12\n"), "--tip", "main", "--repo", str(self.repo)])
        self.assertEqual(caught.exception.code, 2)

    def test_inventory_match_passes(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        b = self.commit("b.txt", "b\n", "b")
        inv = inventory_table([(a, "A", "on record"), (b, "B", "on record")])
        code, out = self.run_main(f"A {a}\nB {b}\n", "main", inventory=inv)
        self.assertEqual(code, 0, out)

    def test_missing_row_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        c = self.commit("c.txt", "c\n", "c")
        inv = inventory_table([(a, "A", "on record"), (c, "C", "on record")])
        code, out = self.run_main(f"A {a}\n", "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("missing row: C", out)

    def test_extra_row_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        b = self.commit("b.txt", "b\n", "b")
        inv = inventory_table([(a, "A", "on record")])
        code, out = self.run_main(f"A {a}\nB {b}\n", "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("extra row: B", out)

    def test_duplicate_row_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        inv = inventory_table([(a, "A", "on record")])
        code, out = self.run_main(f"A {a}\nB {a}\n", "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("duplicate row", out)

    def test_conditional_row_marked_deferred_passes(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        c = self.commit("c.txt", "c\n", "c")
        inv = inventory_table([(a, "A", "on record"), (c, "C", "CONDITIONAL: only if Sonnet PASS")])
        code, out = self.run_main(f"A {a}\ndeferred: {c}\n", "main", inventory=inv)
        self.assertEqual(code, 0, out)

    def test_conditional_row_absent_without_deferred_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        c = self.commit("c.txt", "c\n", "c")
        inv = inventory_table([(a, "A", "on record"), (c, "C", "CONDITIONAL: only if Sonnet PASS")])
        code, out = self.run_main(f"A {a}\n", "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("CONDITIONAL and not marked deferred", out)

    def test_non_conditional_row_cannot_be_deferred(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        b = self.commit("b.txt", "b\n", "b")
        inv = inventory_table([(a, "A", "on record"), (b, "B", "on record")])
        code, out = self.run_main(f"A {a}\ndeferred: {b}\n", "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("not CONDITIONAL", out)

    def test_deferred_row_that_is_present_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        c = self.commit("c.txt", "c\n", "c")
        inv = inventory_table([(a, "A", "on record"), (c, "C", "CONDITIONAL: only if Sonnet PASS")])
        code, out = self.run_main(f"A {a}\nC {c}\ndeferred: {c}\n", "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("also a manifest row", out)

    def test_inventory_row_without_sha_is_an_error(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        inv = inventory_table([(a, "A", "on record"),
                               ("successor TBD", "GATE-MANIFEST-CHECK-01", "CONDITIONAL: Terra PASS")])
        code, out = self.run_main(f"A {a}\n", "main", inventory=inv)
        self.assertEqual(code, 2, out)
        self.assertIn("no reviewed SHA", out)

    def test_inventory_sha_not_in_repo_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        inv = inventory_table([(a, "A", "on record"), (MISSING_SHA, "X", "on record")])
        code, out = self.run_main(f"A {a}\n", "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("does not resolve", out)

    def test_inventory_without_the_target_header_is_an_error(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        code, out = self.run_main(f"A {a}\n", "main", inventory="# Expected inventory with no table\n")
        self.assertEqual(code, 2, out)
        self.assertIn("no table with the header", out)

    def test_unrelated_table_fails(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        c = self.commit("c.txt", "c\n", "c")
        inv = inventory_table([(a, "A", "on record")]) + f"\n| Name | SHA |\n|---|---|\n| C | {c} |\n"
        code, out = self.run_main(f"A {a}\n", "main", inventory=inv)
        self.assertEqual(code, 2, out)
        self.assertIn("unrelated table", out)

    def test_second_target_table_is_an_error(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        inv = inventory_table([(a, "A", "on record")]) + "\n" + inventory_table([(a, "A", "on record")])
        code, out = self.run_main(f"A {a}\n", "main", inventory=inv)
        self.assertEqual(code, 2, out)
        self.assertIn("second target table", out)

    def test_target_row_with_wrong_cell_count_is_an_error(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        inv = ("| Group | Item | Reviewed tip SHA | Review |\n|---|---|---|---|\n"
               f"| g | A | {a} |\n")
        code, out = self.run_main(f"A {a}\n", "main", inventory=inv)
        self.assertEqual(code, 2, out)
        self.assertIn("needs 4 cells", out)

    def test_malformed_overlap_declaration_is_an_error(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        inv = inventory_table([(a, "A", "on record")]) + "overlap: nope\n"
        code, out = self.run_main(f"A {a}\n", "main", inventory=inv)
        self.assertEqual(code, 2, out)
        self.assertIn("malformed overlap line", out)

    # ---- survival and overlaps (a legitimate overlap needs all of: declared in the inventory,
    #      named in the manifest, descends from the row, not a revert, and the chain check)

    def test_fix_reverted_on_tip_is_a_gap(self):
        fix, _ = self.revert_fixture()
        inv = inventory_table([(fix, "FIX", "on record")])
        code, out = self.run_main(f"FIX {fix}\n", "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("does not reverse-apply", out)

    def test_declared_full_revert_is_rejected(self):
        fix, revert = self.revert_fixture()
        inv = inventory_table([(fix, "FIX", "on record"), (revert, "REVERT", "on record")])
        inv += f"overlap: {fix} by {revert}\n"
        text = f"FIX {fix}\noverlaps: {revert}\nREVERT {revert}\n"
        code, out = self.run_main(text, "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("is a revert of", out)

    def test_undeclared_overlap_is_rejected(self):
        fix, revert = self.revert_fixture()
        inv = inventory_table([(fix, "FIX", "on record"), (revert, "REVERT", "on record")])
        text = f"FIX {fix}\noverlaps: {revert}\nREVERT {revert}\n"
        code, out = self.run_main(text, "main", inventory=inv)
        self.assertEqual(code, 1, out)
        self.assertIn("undeclared overlap", out)

    def test_declared_fix_forward_overlap_is_accepted(self):
        # A later commit appends to the fix. The fix's own diff no longer reverse-applies at the
        # end of the tip, but undoing the later commit first and then the fix does apply.
        self.commit("f.txt", "one\n", "base")
        fix = self.commit("f.txt", "one\nfix\n", "the fix")
        later = self.commit("f.txt", "one\nfix\nmore\n", "later commit appends to the fix")
        inv = inventory_table([(fix, "FIX", "on record"), (later, "LATER", "on record")])
        inv += f"overlap: {fix} by {later}\n"
        text = f"FIX {fix}\noverlaps: {later}\nLATER {later}\n"
        code, out = self.run_main(text, "main", inventory=inv)
        self.assertEqual(code, 0, out)
        self.assertIn("chain checked", out)
        self.assertIn("declared overlaps: 1", out)
        self.assertIn(f"overlap declared: {fix[:9]} by {later[:9]}: 1 of 1 hunk(s)", out)

    def test_unused_declaration_is_printed_and_passes(self):
        # Nothing touches fix's line on the tip, so the declared overlap is unused. It is still
        # printed, with 0 overlapping hunks, and it is not a gap.
        self.commit("f.txt", "one\n", "base")
        fix = self.commit("f.txt", "one\nfix\n", "the fix")
        later = self.commit("g.txt", "g\n", "later commit touches another file")
        inv = inventory_table([(fix, "FIX", "on record"), (later, "LATER", "on record")])
        inv += f"overlap: {fix} by {later}\n"
        code, out = self.run_main(f"FIX {fix}\nLATER {later}\n", "main", inventory=inv)
        self.assertEqual(code, 0, out)
        self.assertIn("declared overlaps: 1", out)
        self.assertIn(f"UNUSED overlap declaration: {fix[:9]} by {later[:9]}: 0 of 1 hunk(s)", out)

    def test_receipt_lists_declared_overlaps_and_verdict(self):
        self.commit("f.txt", "one\n", "base")
        fix = self.commit("f.txt", "one\nfix\n", "the fix")
        later = self.commit("f.txt", "one\nfix\nmore\n", "later commit appends to the fix")
        inv = inventory_table([(fix, "FIX", "on record"), (later, "LATER", "on record")])
        inv += f"overlap: {fix} by {later}\n"
        receipt = self.tmp / "receipt.txt"
        code, out = self.run_main(f"FIX {fix}\noverlaps: {later}\nLATER {later}\n", "main",
                                  "--receipt", str(receipt), inventory=inv)
        self.assertEqual(code, 0, out)
        written = receipt.read_text(encoding="utf-8")
        self.assertIn("overlap declared: ", written)
        self.assertIn("1 of 1 hunk(s)", written)
        self.assertIn("gate-manifest: all 2 item(s) present", written)

    def test_two_far_apart_edits_are_two_hunk_units(self):
        self.commit("f.txt", "".join(f"line{i}\n" for i in range(1, 21)), "base")
        edited = self.commit("f.txt", "".join(
            f"changed{i}\n" if i in (2, 19) else f"line{i}\n" for i in range(1, 21)), "two edits")
        units = gm.hunk_units(gm.full_diff(str(self.repo), edited))
        self.assertEqual(len(units), 2)
        self.assertTrue(all(unit.startswith(b"diff --git ") for unit in units))

    def test_declared_overlap_is_documented_as_a_reviewed_exception(self):
        self.assertIn("reviewed exception, not proof of survival", gm.__doc__)

    def test_receipt_refuses_an_existing_receipt_file(self):
        self.commit("f.txt", "one\n", "base")
        fix = self.commit("f.txt", "one\nfix\n", "the fix")
        receipt = self.tmp / "receipt.txt"
        receipt.write_text("PRIOR EVIDENCE\n", encoding="utf-8")
        code, out = self.run_main(f"FIX {fix}\n", "main", "--receipt", str(receipt))
        self.assertEqual(code, 2, out)
        self.assertIn("already exists", out)
        self.assertEqual(receipt.read_text(encoding="utf-8"), "PRIOR EVIDENCE\n")

    def test_receipt_refuses_the_manifest_path(self):
        self.commit("f.txt", "one\n", "base")
        fix = self.commit("f.txt", "one\nfix\n", "the fix")
        manifest_text = f"FIX {fix}\n"
        code, out = self.run_main(manifest_text, "main", "--receipt", str(self.tmp / "manifest.txt"))
        self.assertEqual(code, 2, out)
        self.assertIn("input file", out)
        self.assertEqual((self.tmp / "manifest.txt").read_text(encoding="utf-8"), manifest_text)

    def test_receipt_refuses_the_inventory_path(self):
        self.commit("f.txt", "one\n", "base")
        fix = self.commit("f.txt", "one\nfix\n", "the fix")
        inventory = inventory_table([(fix, "FIX", "on record")])
        code, out = self.run_main(f"FIX {fix}\n", "main",
                                  "--receipt", str(self.tmp / "inventory.md"), inventory=inventory)
        self.assertEqual(code, 2, out)
        self.assertIn("input file", out)
        self.assertEqual((self.tmp / "inventory.md").read_text(encoding="utf-8"), inventory)

    def test_merge_row_survives_on_the_tip(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("work", "main")
        work = self.commit("c.txt", "c\n", "work: c")
        self.checkout_new("feat", "main")
        self.commit("a.txt", "a\n", "feat: a")
        self.checkout_new("merged", work)
        git(self.repo, *IDENT, "merge", "-q", "--no-ff", "-m", "merge feat", "feat")
        merge = git(self.repo, "rev-parse", "HEAD")
        code, out = self.run_main(f"M {merge}\n", "merged")
        self.assertEqual(code, 0, out)

    # ---- manifest, usage and git errors

    def test_malformed_manifests_exit_2(self):
        bad = [
            "equivalent: abcdef1 tree-verified by Terra ref\n",  # no task line before it
            "A abcdef12\nA abcdef13\n",                           # duplicate task
            "A not-a-sha\n",                                      # not a SHA
            "# only a comment\n",                                 # no items
            "A abcdef12\nequivalent: nope\n",                     # malformed equivalent line
            "A abcdef12\noverlaps: nope\n",                       # malformed overlaps line
            "deferred: nope\n",                                   # malformed deferred line
        ]
        for text in bad:
            code, out = self.run_main(text, "main")
            self.assertEqual(code, 2, f"{text!r}: {out}")

    def test_unresolvable_tip_exits_2(self):
        a = self.commit("a.txt", "a\n", "a")
        code, out = self.run_main(f"A {a}\n", "no-such-ref")
        self.assertEqual(code, 2, out)
        self.assertIn("tip does not resolve", out)

    def test_not_a_git_repository_exits_2(self):
        inventory_path = self.tmp / "inventory.md"
        inventory_path.write_text(inventory_table([(MISSING_SHA, "A", "on record")]), encoding="utf-8")
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
            code = gm.main(["--manifest", self.manifest_file(f"A {MISSING_SHA}\n"),
                            "--expected-inventory", str(inventory_path), "--tip", "main",
                            "--repo", str(self.tmp / "not-a-repo")])
        self.assertEqual(code, 2, buf.getvalue())

    def test_git_failure_while_reading_patches_exits_2(self):
        reviewed, equivalent = self.equivalence_fixture("same\n", "same\n")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        real = gm.git_raw

        def failing_diff(repo, args, stdin=None, index_file=None):
            if args and args[0] in ("diff", "diff-tree"):
                return 128, b"", "fatal: simulated failure"
            return real(repo, args, stdin, index_file)

        with mock.patch.object(gm, "git_raw", new=failing_diff):
            code, out = self.run_main(text, "main")
        self.assertEqual(code, 2, out)
        self.assertIn("simulated failure", out)

    def test_invalid_utf8_manifest_exits_3(self):
        self.commit("base.txt", "base\n", "base")
        path = self.tmp / "bad_manifest.txt"
        path.write_bytes(b"A " + b"\xff\xfe" + b"\n")
        inventory_path = self.tmp / "inventory.md"
        inventory_path.write_text(inventory_table([(MISSING_SHA, "A", "on record")]), encoding="utf-8")
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
            code = gm.main(["--manifest", str(path), "--expected-inventory", str(inventory_path),
                            "--tip", "main", "--repo", str(self.repo)])
        self.assertEqual(code, 3, buf.getvalue())
        self.assertIn("not valid UTF-8", buf.getvalue())
        self.assertNotIn("Traceback", buf.getvalue())

    def test_invalid_utf8_git_output_exits_3(self):
        self.commit("base.txt", "base\n", "base")

        def garbage(repo, args, stdin=None, index_file=None):
            return 0, b"\xff\n", ""

        with mock.patch.object(gm, "git_raw", new=garbage):
            code, out = self.run_main(f"A {MISSING_SHA}\n", "main")
        self.assertEqual(code, 3, out)
        self.assertIn("not valid UTF-8", out)
        self.assertNotIn("Traceback", out)

    def test_decode_utf8_rejects_invalid_bytes(self):
        self.assertEqual(gm.decode_utf8(b"plain", "git output"), "plain")
        with self.assertRaises(gm.EncodingError):
            gm.decode_utf8(b"ok\xff", "git output")

    def test_printable_escapes_non_ascii(self):
        self.assertEqual(gm.printable("café"), "caf\\xe9")

    def test_git_failure_is_raised_not_read_as_not_an_ancestor(self):
        self.commit("base.txt", "base\n", "base")
        with self.assertRaises(gm.GateError):
            gm.is_ancestor(str(self.repo), "not-a-commit-anywhere", "main")


if __name__ == "__main__":
    unittest.main()
