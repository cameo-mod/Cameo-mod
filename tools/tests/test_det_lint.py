"""Tests for tools/det_lint.py (DET-LINT-01 stage 1). Run only with the Leader's or Orchestrator's slot word."""

import datetime
import io
import json
import os
import shutil
import sys
import tempfile
import unittest
from unittest import mock

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.abspath(os.path.join(HERE, ".."))
sys.path.insert(0, TOOLS)

import det_lint  # noqa: E402

FIXTURE_ROOT = os.path.join(HERE, "fixtures", "det_lint")
FIXTURE_REL = "OpenRA.Mods.Cameo/Traits/BotModules/Sample.cs"
BOT = "OpenRA.Mods.Cameo/Traits/BotModules/Probe.cs"
TRAIT = "OpenRA.Mods.Cameo/Traits/Foo.cs"
TODAY = datetime.date(2026, 12, 13)
CEILING = "2027-01-31"
EARLIER = "2026-06-01"
ARGS_TODAY = ["--today", TODAY.isoformat()]


def _read(path):
    with open(path, encoding="utf-8-sig") as fh:
        return fh.read()


def _rules(src, rel=BOT):
    findings, errors = det_lint.scan_file(rel, src)
    return sorted(f["rule"] for f in findings), errors


def _wrap(line):
    return "class C\n{\n\tvoid M()\n\t{\n\t\t" + line + "\n\t}\n}\n"


class DetLintTest(unittest.TestCase):

    def setUp(self):
        # DL4_FLOAT_HOLDERS is module state: each test starts with no holders.
        patcher = mock.patch.dict(det_lint.DL4_FLOAT_HOLDERS, {}, clear=True)
        patcher.start()
        self.addCleanup(patcher.stop)

    def _tree(self):
        tmp = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, tmp, True)
        return tmp

    def _write(self, root, rel, text):
        full = os.path.join(root, rel)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, "w", encoding="utf-8", newline="\n") as fh:
            fh.write(text)
        return full

    def test_fixture_has_one_finding_per_rule_and_dev_block_is_silent(self):
        text = _read(os.path.join(FIXTURE_ROOT, FIXTURE_REL))
        findings, errors = det_lint.scan_file(FIXTURE_REL, text)
        self.assertEqual(errors, [])
        self.assertEqual(sorted(f["rule"] for f in findings),
                         ["DL1", "DL1", "DL2", "DL3", "DL3", "DL4", "DL5", "DL6", "DL6"])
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
               "\t// det-lint: allow DL6 owner=haiku reason=\"test only\" expires=" + CEILING + "\n"
               "\tint x = y.GetHashCode();\n}\n")
        findings, errors = det_lint.scan_file(TRAIT, src)
        self.assertEqual(errors, [])
        self.assertEqual(len(findings), 1)
        self.assertEqual(det_lint.classify(findings[0], {}, TODAY), "inline")
        findings, _ = det_lint.scan_file(TRAIT, src.replace(CEILING, EARLIER))
        self.assertEqual(det_lint.classify(findings[0], {}, TODAY), "expired-inline")

    def test_expiry_must_be_a_strict_date_no_later_than_the_ceiling(self):
        def errors_for(expires):
            src = ("class Foo\n{\n\t// det-lint: allow DL6 owner=haiku reason=\"r\" expires=" + expires + "\n"
                   "\tint x = y.GetHashCode();\n}\n")
            return det_lint.scan_file(TRAIT, src)[1]

        self.assertEqual(errors_for(CEILING), [])
        for bad in ("2027-02-01", "2026-13-01", "2027-02-30", "20270131", "2027-W05-1", "2027-1-31"):
            self.assertEqual(len(errors_for(bad)), 1, bad)

    def test_malformed_inline_exemption_is_an_error(self):
        src = "class Foo\n{\n\t// det-lint: allow DL6 owner=haiku\n\tint x = y.GetHashCode();\n}\n"
        _, errors = det_lint.scan_file(TRAIT, src)
        self.assertEqual(len(errors), 1)

    def test_baseline_status_rules(self):
        finding = {"key": "k1", "inline": None}
        good = {"status": "accepted", "owner": "haiku", "reason": "r", "expires": CEILING}
        self.assertEqual(det_lint.classify(finding, {"k1": good}, TODAY), "accepted")
        late = dict(good, expires=EARLIER)
        self.assertEqual(det_lint.classify(finding, {"k1": late}, TODAY), "expired")
        no_owner = dict(good, owner="")
        self.assertEqual(det_lint.classify(finding, {"k1": no_owner}, TODAY), "invalid")
        past_ceiling = dict(good, expires="2027-02-01")
        self.assertEqual(det_lint.classify(finding, {"k1": past_ceiling}, TODAY), "invalid")
        self.assertEqual(det_lint.classify(finding, {"k1": {"status": "unaudited"}}, TODAY), "unaudited")
        self.assertEqual(det_lint.classify(finding, {}, TODAY), "new")

    def test_check_round_trip_and_identical_duplicate_fails_once(self):
        root = self._tree()
        path = self._write(root, FIXTURE_REL, _read(os.path.join(FIXTURE_ROOT, FIXTURE_REL)))
        args = ["--root", root, "--baseline", "base.json"] + ARGS_TODAY
        self.assertEqual(det_lint.main(["--write-baseline"] + args, io.StringIO()), 0)
        out = io.StringIO()
        self.assertEqual(det_lint.main(["--check"] + args, out), 0, out.getvalue())
        with open(path, "a", encoding="utf-8") as fh:
            fh.write("\t\t\tvar seed = name.GetHashCode();\n")
        out = io.StringIO()
        self.assertEqual(det_lint.main(["--check"] + args, out), 1)
        self.assertIn("DL6: new=1, unaudited=2", out.getvalue())
        self.assertIn("[new]", out.getvalue())

    def test_check_and_report_never_write_the_baseline(self):
        root = self._tree()
        self._write(root, FIXTURE_REL, _read(os.path.join(FIXTURE_ROOT, FIXTURE_REL)))
        args = ["--root", root, "--baseline", "absent.json"] + ARGS_TODAY
        self.assertEqual(det_lint.main(["--check"] + args, io.StringIO()), 1)
        self.assertEqual(det_lint.main(["--report"] + args, io.StringIO()), 0)
        self.assertFalse(os.path.exists(os.path.join(root, "absent.json")))

    def test_expired_baseline_entry_fails_check(self):
        root = self._tree()
        self._write(root, FIXTURE_REL, _read(os.path.join(FIXTURE_ROOT, FIXTURE_REL)))
        args = ["--root", root, "--baseline", "base.json"] + ARGS_TODAY
        self.assertEqual(det_lint.main(["--write-baseline"] + args, io.StringIO()), 0)
        base = os.path.join(root, "base.json")
        with open(base, encoding="utf-8") as fh:
            data = json.load(fh)
        for entry in data["entries"]:
            entry.update(status="accepted", owner="haiku", reason="test", expires=EARLIER)
        with open(base, "w", encoding="utf-8") as fh:
            json.dump(data, fh)
        out = io.StringIO()
        self.assertEqual(det_lint.main(["--check"] + args, out), 1)
        self.assertIn("[expired]", out.getvalue())

    def test_expired_inline_exemption_fails_check(self):
        root = self._tree()
        src = ("class Foo\n{\n\t// det-lint: allow DL6 owner=haiku reason=\"test\" expires=" + EARLIER + "\n"
               "\tint x = y.GetHashCode();\n}\n")
        self._write(root, TRAIT, src)
        out = io.StringIO()
        self.assertEqual(det_lint.main(["--check", "--root", root, "--baseline", "none.json"] + ARGS_TODAY, out), 1)
        self.assertIn("[expired-inline]", out.getvalue())

    def test_write_baseline_refuses_a_malformed_exemption(self):
        root = self._tree()
        self._write(root, TRAIT, "class Foo\n{\n\t// det-lint: allow DL6 owner=haiku\n"
                                 "\tint x = y.GetHashCode();\n}\n")
        args = ["--root", root, "--baseline", "b.json"] + ARGS_TODAY
        self.assertEqual(det_lint.main(["--write-baseline"] + args, io.StringIO()), 1)
        self.assertFalse(os.path.exists(os.path.join(root, "b.json")))

    def test_bad_today_is_rejected(self):
        root = self._tree()
        self.assertEqual(det_lint.main(["--check", "--root", root, "--today", "2026-13-01"], io.StringIO()), 2)

    def test_dl5_positive_and_negatives(self):
        self.assertEqual(_rules(_wrap("var a = xs.OrderBy(p => p.Id).First();"), TRAIT)[0], ["DL5"])
        self.assertEqual(_rules(_wrap("var a = xs.OrderBy(p => p.Id).ThenBy(p => p.Name).First();"), TRAIT)[0], [])
        self.assertEqual(_rules(_wrap("var a = xs.OrderBy(p => p.Id).First();"), "OpenRA.Mods.Cameo/Logic/Foo.cs")[0],
                         [])

    def test_dl3_environment_newline_is_not_a_clock_read(self):
        self.assertEqual(_rules(_wrap("var nl = System.Environment.NewLine;"), TRAIT)[0], [])
        self.assertEqual(_rules(_wrap("var n = System.Environment.TickCount;"), TRAIT)[0], ["DL3"])

    def test_dl1_and_dl4_are_bot_scope_only(self):
        self.assertEqual(_rules(_wrap("var r = 0.5;"), TRAIT)[0], [])
        self.assertEqual(_rules("class C\n{\n\tstatic int counter;\n}\n", TRAIT)[0], [])
        self.assertEqual(_rules(_wrap("var r = 0.5;"), BOT)[0], ["DL4"])
        self.assertEqual(_rules("class C\n{\n\tstatic int counter;\n}\n", BOT)[0], ["DL1"])

    def test_dl1_catches_random_concurrent_and_modifier_forms(self):
        cases = {
            "static readonly System.Random rng = new(1);": ["DL1"],
            "static readonly ConcurrentDictionary<int, int> d = new();": ["DL1"],
            "protected internal static int shared;": ["DL1"],
            "[ThreadStatic] static int perThread;": ["DL1"],
            "static (int, int) last;": ["DL1"],
            "static readonly string Name = \"x\";": [],
            "static int Count { get; }": [],
            "static bool Enabled => true;": [],
            "static int Plain(int x) => x;": [],
        }
        for line, want in cases.items():
            self.assertEqual(_rules("class C\n{\n\t" + line + "\n}\n", BOT)[0], want, line)

    def test_dl2_only_in_constructor_bodies(self):
        src = ("class Foo\n{\n"
               "\tpublic Foo(World w)\n\t{\n\t\tn = w.Players.Count();\n\t}\n"
               "\tvoid M(World w)\n\t{\n\t\tvar k = w.Players.Count();\n\t}\n}\n")
        findings, _ = det_lint.scan_file(TRAIT, src)
        self.assertEqual([(f["rule"], f["line"]) for f in findings], [("DL2", 5)])

    def test_interpolation_holes_are_linted(self):
        self.assertEqual(_rules(_wrap('var k = $"{kind}:{squad?.GetHashCode() ?? 0}";'))[0], ["DL6"])
        self.assertEqual(_rules(_wrap('var s = $@"{System.DateTime.Now}";'))[0], ["DL3"])
        self.assertEqual(_rules(_wrap('var s = @$"{System.DateTime.Now}";'))[0], ["DL3"])
        self.assertEqual(_rules(_wrap('var t = $"{{GetHashCode()}}";'))[0], [])
        self.assertEqual(_rules(_wrap('var c = $"{(flag ? "a" : "b.GetHashCode()")}";'))[0], [])
        self.assertEqual(_rules(_wrap('var f = $"{count:0.00}";'))[0], [])
        self.assertEqual(_rules(_wrap('var g = $"{ratio * 0.5}";'))[0], ["DL4"])

    def test_strings_comments_char_literals_and_dev_else_are_handled(self):
        self.assertEqual(_rules('var s = "x.GetHashCode()";\n')[0], [])
        self.assertEqual(_rules("// x.GetHashCode()\n")[0], [])
        self.assertEqual(_rules("/* Environment.TickCount */ int a;\n", TRAIT)[0], [])
        self.assertEqual(_rules('var v = @"a""b.GetHashCode()";\n')[0], [])
        self.assertEqual(_rules("char q = '\"';\nvar z = w.GetHashCode();\n")[0], ["DL6"])
        dev_else = ("#if CAMEO_DEV_LOGGING\n"
                    "var a = Stopwatch.GetTimestamp();\n"
                    "#else\n"
                    "var b = Stopwatch.GetTimestamp();\n"
                    "#endif\n")
        findings, _ = det_lint.scan_file(BOT, dev_else)
        self.assertEqual([(f["rule"], f["line"]) for f in findings], [("DL3", 4)])

    def test_bom_first_dev_directive_is_still_recognised(self):
        root = self._tree()
        self._write(root, BOT, "\ufeff#if CAMEO_DEV_LOGGING\nvar t = Stopwatch.GetTimestamp();\n#endif\n")
        findings, errors = det_lint.scan_tree(root)
        self.assertEqual(errors, [])
        self.assertEqual([f for f in findings if f["rule"] == "DL3"], [])

    def test_float_holders_exempt_dl4_until_their_expiry_and_are_validated(self):
        findings, _ = det_lint.scan_file(BOT, "class C\n{\n\tdouble r = 0.5;\n}\n")
        self.assertEqual([f["rule"] for f in findings], ["DL4"])
        good = {"owner": "haiku", "reason": "r", "expires": CEILING}
        with mock.patch.dict(det_lint.DL4_FLOAT_HOLDERS, {BOT: good}):
            self.assertEqual(det_lint.classify(findings[0], {}, TODAY), "accepted")
        with mock.patch.dict(det_lint.DL4_FLOAT_HOLDERS, {BOT: dict(good, expires=EARLIER)}):
            self.assertEqual(det_lint.classify(findings[0], {}, TODAY), "expired")
        with mock.patch.dict(det_lint.DL4_FLOAT_HOLDERS, {BOT: dict(good, owner="")}):
            self.assertEqual(det_lint.classify(findings[0], {}, TODAY), "invalid")

    def test_float_holders_file_is_validated(self):
        root = self._tree()
        path = os.path.join(root, det_lint.FLOAT_HOLDERS_RELPATH)
        os.makedirs(os.path.dirname(path))
        good = {"owner": "haiku", "reason": "r", "expires": CEILING}
        with open(path, "w", encoding="utf-8") as fh:
            json.dump({"version": 1, "holders": {BOT: good, TRAIT: dict(good, expires="2027-02-01")}}, fh)
        holders, errors = det_lint.load_float_holders(path)
        self.assertEqual(sorted(holders), sorted([BOT, TRAIT]))
        self.assertEqual(len(errors), 1)
        with open(path, "w", encoding="utf-8") as fh:
            json.dump(["not", "an", "object"], fh)
        holders, errors = det_lint.load_float_holders(path)
        self.assertEqual(holders, {})
        self.assertEqual(len(errors), 1)

    def _write_holders(self, root, holders):
        path = os.path.join(root, det_lint.FLOAT_HOLDERS_RELPATH)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "w", encoding="utf-8") as fh:
            json.dump({"version": 1, "holders": holders}, fh)

    def test_the_committed_float_holders_file_is_valid(self):
        # Pinned at the 20 learnables.yaml owners that carry a float or double keyword (see generated_by).
        holders, errors = det_lint.load_float_holders(os.path.join(TOOLS, "det_lint_float_holders.json"))
        self.assertEqual(errors, [])
        self.assertEqual(len(holders), 20)
        root = os.path.abspath(os.path.join(TOOLS, ".."))
        for rel, entry in holders.items():
            self.assertTrue(det_lint.valid_exemption(entry), rel)
            self.assertLessEqual(entry["expires"], det_lint.MAX_EXPIRY.isoformat(), rel)
            self.assertTrue(os.path.exists(os.path.join(root, rel)), rel)

    def test_main_with_an_expired_float_holder_fails_check(self):
        root = self._tree()
        self._write(root, BOT, "class C\n{\n\tdouble r = 0.5;\n}\n")
        self._write_holders(root, {BOT: {"owner": "haiku", "reason": "r", "expires": EARLIER}})
        out = io.StringIO()
        self.assertEqual(det_lint.main(["--check", "--root", root, "--baseline", "none.json"] + ARGS_TODAY, out), 1,
                         out.getvalue())
        self.assertIn("[expired]", out.getvalue())

    def test_main_with_a_current_float_holder_passes_check(self):
        root = self._tree()
        self._write(root, BOT, "class C\n{\n\tdouble r = 0.5;\n}\n")
        self._write_holders(root, {BOT: {"owner": "haiku", "reason": "r", "expires": CEILING}})
        out = io.StringIO()
        self.assertEqual(det_lint.main(["--check", "--root", root, "--baseline", "none.json"] + ARGS_TODAY, out), 0,
                         out.getvalue())


if __name__ == "__main__":
    unittest.main()
