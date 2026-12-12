"""Tests for tools/gate_manifest_check_01.py on a temporary git repository.

The tests create their own repository under a temp directory and never touch the
working repo. They are NOT run by Code Monkey (static only); the Leader runs them.
"""
import contextlib
import io
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(TOOLS))
import gate_manifest_check_01 as gm  # noqa: E402

IDENT = ["-c", "user.name=gate-test", "-c", "user.email=gate-test@example.invalid"]
MISSING_SHA = "0123456789abcdef0123456789abcdef01234567"


def git(repo, *args):
    return subprocess.run(["git", "-C", str(repo), *args], check=True, capture_output=True, text=True).stdout.strip()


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

    def run_main(self, manifest_text, tip, *extra):
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
            code = gm.main(["--manifest", self.manifest_file(manifest_text), "--tip", tip,
                            "--repo", str(self.repo), *extra])
        return code, buf.getvalue()

    def equivalence_fixture(self, reviewed_text, equivalent_text, path="x.txt"):
        """A reviewed commit on side and an equivalent commit on main, both touching `path`."""
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit(path, reviewed_text, "reviewed change")
        self.checkout("main")
        equivalent = self.commit(path, equivalent_text, "equivalent change")
        return reviewed, equivalent

    # ---- ancestry

    def test_items_in_tip_history_pass(self):
        self.commit("base.txt", "base\n", "base")
        a = self.commit("a.txt", "a\n", "a")
        b = self.commit("b.txt", "b\n", "b")
        gaps, notes = gm.check(str(self.repo), "main", gm.parse_manifest(f"A {a}\nB {b}\n"))
        self.assertEqual(gaps, [])
        self.assertEqual(len(notes), 2)
        code, text = self.run_main(f"A {a}\nB {b}\n", "main")
        self.assertEqual(code, 0, text)

    def test_missing_item_without_equivalence_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        s = self.commit("s.txt", "s\n", "side only")
        self.checkout("main")
        code, text = self.run_main(f"S {s}\n", "main")
        self.assertEqual(code, 1, text)
        self.assertIn("S: ", text)
        self.assertIn("has no equivalent line", text)
        self.assertIn("refuse the combined suite", text)

    def test_unknown_reviewed_sha_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        gaps, _ = gm.check(str(self.repo), "main", gm.parse_manifest(f"U {MISSING_SHA}\n"))
        self.assertEqual(len(gaps), 1)
        self.assertIn("does not resolve", gaps[0])

    # ---- equivalence (verification is always on)

    def test_on_tip_equivalent_with_same_change_passes_by_default(self):
        reviewed, equivalent = self.equivalence_fixture("same\n", "same\n")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        gaps, notes = gm.check(str(self.repo), "main", gm.parse_manifest(text))
        self.assertEqual(gaps, [])
        self.assertTrue(any("tree-verified" in note for note in notes), notes)
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 0, out)

    def test_unrelated_on_tip_equivalent_is_a_gap_by_default(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit("x.txt", "same\n", "reviewed change")
        self.checkout("main")
        unrelated = self.commit("y.txt", "unrelated\n", "unrelated commit on the tip")
        text = f"X {reviewed}\nequivalent: {unrelated} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("changes other paths", out)

    def test_equivalence_with_different_content_is_a_gap(self):
        reviewed, equivalent = self.equivalence_fixture("same\n", "other\n")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("differs", out)
        self.assertIn("x.txt", out)

    def test_equivalence_changing_other_paths_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        (self.repo / "x.txt").write_text("same\n", encoding="utf-8")
        (self.repo / "z.txt").write_text("z\n", encoding="utf-8")
        git(self.repo, "add", "x.txt", "z.txt")
        git(self.repo, *IDENT, "commit", "-q", "-m", "reviewed: two paths")
        reviewed = git(self.repo, "rev-parse", "HEAD")
        self.checkout("main")
        equivalent = self.commit("x.txt", "same\n", "equivalent: one path")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("changes other paths", out)

    def test_equivalent_outside_tip_history_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit("x.txt", "same\n", "reviewed change")
        self.checkout("main")
        self.checkout_new("other", "main")
        equivalent = self.commit("x.txt", "same\n", "equivalent off the tip")
        self.checkout("main")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("not in the tip history", out)

    def test_verify_flag_is_accepted_for_compatibility(self):
        reviewed, equivalent = self.equivalence_fixture("same\n", "same\n")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main", "--verify-equivalence")
        self.assertEqual(code, 0, out)

    def test_mode_only_difference_is_a_gap(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        (self.repo / "x.txt").write_text("same\n", encoding="utf-8")
        git(self.repo, "add", "x.txt")
        git(self.repo, "update-index", "--chmod=+x", "x.txt")
        git(self.repo, *IDENT, "commit", "-q", "-m", "reviewed: executable")
        reviewed = git(self.repo, "rev-parse", "HEAD")
        self.checkout("main")
        equivalent = self.commit("x.txt", "same\n", "equivalent: plain mode")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("mode, type or object", out)

    def test_equivalent_off_tip_is_a_gap_by_default(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit("x.txt", "same\n", "reviewed change")
        self.checkout("main")
        self.checkout_new("other", "main")
        equivalent = self.commit("x.txt", "same\n", "equivalent off the tip")
        self.checkout("main")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 1, out)
        self.assertIn("not in the tip history", out)

    def test_off_tip_equivalent_accepted_only_when_named(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit("x.txt", "same\n", "reviewed change")
        self.checkout("main")
        self.checkout_new("other", "main")
        equivalent = self.commit("x.txt", "same\n", "equivalent off the tip")
        self.checkout("main")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main", "--accept-off-tip-equivalent", "X")
        self.assertEqual(code, 0, out)
        self.assertIn("OFF-TIP, ACCEPTED by flag", out)
        self.assertIn("tree-verified", out)
        code, out = self.run_main(text, "main", "--accept-off-tip-equivalent", "Y")
        self.assertEqual(code, 2, out)
        self.assertIn("names no manifest item", out)

    def test_accepted_off_tip_equivalent_still_has_to_match(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        reviewed = self.commit("x.txt", "same\n", "reviewed change")
        self.checkout("main")
        self.checkout_new("other", "main")
        equivalent = self.commit("x.txt", "other\n", "different content off the tip")
        self.checkout("main")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main", "--accept-off-tip-equivalent", "X")
        self.assertEqual(code, 1, out)
        self.assertIn("differs", out)

    # ---- manifest and usage errors

    def test_malformed_manifests_exit_2(self):
        bad = [
            "equivalent: abcdef1 tree-verified by Terra ref\n",  # no task line before it
            "A abcdef12\nA abcdef13\n",                           # duplicate task
            "A not-a-sha\n",                                      # not a SHA
            "# only a comment\n",                                 # no items
            "A abcdef12\nequivalent: nope\n",                     # malformed equivalent line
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
        gm_text = f"A {MISSING_SHA}\n"
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
            code = gm.main(["--manifest", self.manifest_file(gm_text), "--tip", "main",
                            "--repo", str(self.tmp / "not-a-repo")])
        self.assertEqual(code, 2, buf.getvalue())

    def test_invalid_utf8_manifest_exits_3(self):
        self.commit("base.txt", "base\n", "base")
        path = self.tmp / "bad_manifest.txt"
        path.write_bytes(b"A " + b"\xff\xfe" + b"\n")
        buf = io.StringIO()
        with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
            code = gm.main(["--manifest", str(path), "--tip", "main", "--repo", str(self.repo)])
        self.assertEqual(code, 3, buf.getvalue())
        self.assertIn("not valid UTF-8", buf.getvalue())
        self.assertNotIn("Traceback", buf.getvalue())

    def test_decode_utf8_rejects_invalid_bytes(self):
        self.assertEqual(gm.decode_utf8(b"plain", "git output"), "plain")
        with self.assertRaises(gm.EncodingError):
            gm.decode_utf8(b"ok\xff", "git output")

    @unittest.skipIf(sys.platform == "win32", "Windows file names are always UTF-8; an invalid one cannot be made")
    def test_invalid_utf8_git_output_exits_3(self):
        self.commit("base.txt", "base\n", "base")
        self.checkout_new("side", "main")
        bad_name = os.fsdecode(b"bad\xff.txt")
        (self.repo / bad_name).write_text("same\n", encoding="utf-8")
        git(self.repo, "add", bad_name)
        git(self.repo, *IDENT, "commit", "-q", "-m", "reviewed with a non-UTF-8 path")
        reviewed = git(self.repo, "rev-parse", "HEAD")
        self.checkout("main")
        equivalent = self.commit("x.txt", "same\n", "equivalent")
        text = f"X {reviewed}\nequivalent: {equivalent} tree-verified by Terra ref-1\n"
        code, out = self.run_main(text, "main")
        self.assertEqual(code, 3, out)
        self.assertIn("not valid UTF-8", out)

    def test_printable_escapes_non_ascii(self):
        self.assertEqual(gm.printable("café"), "caf\\xe9")

    # ---- git failures

    def test_git_failure_is_raised_not_read_as_not_an_ancestor(self):
        self.commit("base.txt", "base\n", "base")
        with self.assertRaises(gm.GateError):
            gm.is_ancestor(str(self.repo), "not-a-commit-anywhere", "main")


if __name__ == "__main__":
    unittest.main()
