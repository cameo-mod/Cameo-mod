"""Tests for tools/det_lint.py (DET-LINT-01 stage 1). Run only with the Leader's or Orchestrator's slot word."""

import datetime
import io
import os
import shutil
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.abspath(os.path.join(HERE, ".."))
sys.path.insert(0, TOOLS)

import det_lint  # noqa: E402

FIXTURE_ROOT = os.path.join(HERE, "fixtures", "det_lint")
FIXTURE_REL = "OpenRA.Mods.Cameo/Traits/BotModules/Sample.cs"
TODAY = datetime.date(2026, 12, 13)


def _read(path):
    with open(path, encoding="utf-8") as fh:
        return fh.read()


class DetLintTest(unittest.TestCase):

    def test_fixture_has_one_finding_per_rule_and_dev_block_is_silent(self):
        text = _read(os.path.join(FIXTURE_ROOT, FIXTURE_REL))
        findings, errors = det_lint.scan_file(FIXTURE_REL, text)
        self.assertEqual(errors, [])
        self.assertEqual(sorted(f["rule"] for f in findings),
                         ["DL1", "DL1", "DL2", "DL3", "DL4", "DL5", "DL6"])
        lines = text.split("\n")
        start = lines.index("#if CAMEO_DEV_LOGGING") + 1
        end = lines.index("#endif", start) + 1
        for f in findings:
            self.assertFalse(start <= f["line"] <= end, "finding inside the DEV block: " + f["message"])

    def test_keys_do_not_depend_on_line_numbers(self):
        text = _read(os.path.join(FIXTURE_ROOT, FIXTURE_REL))
        before, _ = det_lint.scan_file(FIXTURE_REL, text)
        after, _ = det_lint.scan_file(FIXTURE_REL, "\n\n" + text)
        self.assertEqual(sorted(f["key"] for f in before), sorted(f["key"] for f in after))
        self.assertNotEqual([f["line"] for f in before], [f["line"] for f in after])

    def test_inline_exemption_suppresses_until_its_expiry(self):
        src = ("class Foo\n{\n"
               "\t// det-lint: allow DL6 owner=haiku reason=\"test only\" expires=2099-01-01\n"
               "\tint x = y.GetHashCode();\n}\n")
        findings, errors = det_lint.scan_file("OpenRA.Mods.Cameo/Traits/Foo.cs", src)
        self.assertEqual(errors, [])
        self.assertEqual(len(findings), 1)
        self.assertEqual(det_lint.classify(findings[0], {}, TODAY), "inline")
        expired = src.replace("2099-01-01", "2000-01-01")
        findings, _ = det_lint.scan_file("OpenRA.Mods.Cameo/Traits/Foo.cs", expired)
        self.assertEqual(det_lint.classify(findings[0], {}, TODAY), "expired-inline")

    def test_malformed_inline_exemption_is_an_error(self):
        src = "class Foo\n{\n\t// det-lint: allow DL6 owner=haiku\n\tint x = y.GetHashCode();\n}\n"
        _, errors = det_lint.scan_file("OpenRA.Mods.Cameo/Traits/Foo.cs", src)
        self.assertEqual(len(errors), 1)

    def test_baseline_status_rules(self):
        finding = {"key": "k1", "inline": None}
        good = {"status": "accepted", "owner": "haiku", "reason": "r", "expires": "2027-01-31"}
        self.assertEqual(det_lint.classify(finding, {"k1": good}, TODAY), "accepted")
        late = dict(good, expires="2026-12-01")
        self.assertEqual(det_lint.classify(finding, {"k1": late}, TODAY), "expired")
        no_owner = dict(good, owner="")
        self.assertEqual(det_lint.classify(finding, {"k1": no_owner}, TODAY), "invalid")
        self.assertEqual(det_lint.classify(finding, {"k1": {"status": "unaudited"}}, TODAY), "unaudited")
        self.assertEqual(det_lint.classify(finding, {}, TODAY), "new")

    def test_check_round_trip_and_no_new_rule(self):
        tmp = tempfile.mkdtemp()
        try:
            target = os.path.join(tmp, "OpenRA.Mods.Cameo", "Traits", "BotModules")
            os.makedirs(target)
            shutil.copy(os.path.join(FIXTURE_ROOT, FIXTURE_REL), os.path.join(tmp, FIXTURE_REL))
            args = ["--root", tmp, "--baseline", "base.json", "--today", TODAY.isoformat()]
            out = io.StringIO()
            self.assertEqual(det_lint.main(["--write-baseline"] + args, out), 0)
            out = io.StringIO()
            self.assertEqual(det_lint.main(["--check"] + args, out), 0, out.getvalue())
            with open(os.path.join(tmp, FIXTURE_REL), "a", encoding="utf-8") as fh:
                fh.write("\n// appended\nclass Extra { int z = w.GetHashCode(); }\n")
            out = io.StringIO()
            self.assertEqual(det_lint.main(["--check"] + args, out), 1)
            self.assertIn("DL6", out.getvalue())
        finally:
            shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    unittest.main()
