"""FIXTURE-CONSOL-01 S1 (FIX FIRST successor): isolated tests for tools/tests/rerecord.py.

Everything runs in a temporary directory. No repo fixture is read or written.
Covered: stale value under approval, wrong value refused, drift refused, unknown refused,
digest mode, read-only check, byte-identical repeated applies, sorted LF output, extractor
failure writes nothing, yaml-leaf classification, duplicate keys and ids, golden rendering,
and the FIX FIRST cases: non-canonical manifest refused, bad field types, non-object leaf,
unsafe leaf paths, NaN/Infinity, version moves in each change, write failure exits 2,
leftover temp files reported.
"""

from __future__ import annotations

import io
import json
import pathlib
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))

import rerecord as rr  # noqa: E402


def _extractors(live: dict[str, str], generator: str = "g1", formula: str = "f1") -> dict:
    return {"fake": rr.Extractor("fake", generator, formula, lambda pin, root: live[pin["id"]])}


class RerecordBase(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.root = pathlib.Path(self._tmp.name)
        self.manifest = self.root / "pins.json"

    def tearDown(self):
        self._tmp.cleanup()

    @staticmethod
    def pin(pin_id: str, expected: str, generator: str = "g1", formula: str = "f1", leaf=None) -> dict:
        row = {"id": pin_id, "kind": "fake", "expected": expected, "generator": generator, "formula": formula}
        if leaf is not None:
            row["leaf"] = leaf
        return row

    def write_manifest(self, pins: list[dict]) -> bytes:
        pins = sorted(pins, key=lambda p: p["id"])  # canonical form has pins sorted by id (R1)
        data = rr.canonical_json({"schema": 1, "pins": pins}).encode("utf-8")
        self.manifest.write_bytes(data)
        return data

    def write_expect(self, changes: list[dict]) -> pathlib.Path:
        path = self.root / "expect.json"
        path.write_bytes(rr.canonical_json({"changes": changes}).encode("utf-8"))
        return path

    def run_main(self, argv: list[str], extractors: dict) -> tuple[int, str]:
        out = io.StringIO()
        code = rr.main([*argv, "--manifest", str(self.manifest)], extractors=extractors, root=self.root, out=out)
        return code, out.getvalue()

    def load_manifest(self) -> dict:
        return json.loads(self.manifest.read_text(encoding="utf-8"))


class CheckTest(RerecordBase):
    def test_check_reports_changes_and_never_writes(self):
        before = self.write_manifest([self.pin("a", "1"), self.pin("b", "1")])
        mtime = self.manifest.stat().st_mtime_ns
        code, out = self.run_main(["--check"], _extractors({"a": "2", "b": "1"}))
        self.assertEqual(code, rr.EXIT_PENDING)
        self.assertIn("a\t1\t2\tunknown", out)
        self.assertNotIn("b\t", out)
        self.assertEqual(self.manifest.read_bytes(), before)
        self.assertEqual(self.manifest.stat().st_mtime_ns, mtime)

    def test_check_with_no_changes_exits_zero(self):
        self.write_manifest([self.pin("a", "1")])
        code, _ = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_OK)

    def test_check_refuses_expect_options(self):
        self.write_manifest([self.pin("a", "1")])
        code, _ = self.run_main(["--check", "--expect-digest", "ab"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_check_flags_a_non_canonical_manifest(self):
        self.manifest.write_bytes(b'{"schema": 1, "pins": []}')
        code, out = self.run_main(["--check"], _extractors({}))
        self.assertIn("FORMAT: manifest is not byte-canonical", out)
        self.assertEqual(code, rr.EXIT_PENDING)  # R1: a FORMAT finding is a pending state, not a clean check

    def test_check_reports_leftover_temp_files_without_deleting_them(self):
        self.write_manifest([self.pin("a", "1")])
        leftover = self.root / "pins.json.abc123.tmp"
        leftover.write_text("partial", encoding="utf-8")
        _, out = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertIn("leftover temp file", out)
        self.assertTrue(leftover.exists())


class ApplyTest(RerecordBase):
    def test_stale_value_is_recorded_under_approval(self):
        original = self.write_manifest([self.pin("a", "1", generator="g0"), self.pin("b", "7")])
        expect = self.write_expect([{
            "id": "a", "old": "1", "new": "2", "cause": "generator-change",
            "generator": ["g0", "g1"],
        }])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2", "b": "7"}))
        self.assertEqual(code, rr.EXIT_OK)
        rows = {p["id"]: p for p in self.load_manifest()["pins"]}
        self.assertEqual(rows["a"]["expected"], "2")
        self.assertEqual(rows["a"]["generator"], "g1")
        self.assertEqual(rows["a"]["provenance"], {"last_reason": "generator-change", "tool_version": rr.TOOL_VERSION})
        self.assertEqual(rows["b"], {"id": "b", "kind": "fake", "expected": "7", "generator": "g1", "formula": "f1"})
        self.assertNotEqual(self.manifest.read_bytes(), original)

    def test_wrong_value_is_refused_and_file_untouched(self):
        original = self.write_manifest([self.pin("a", "1")])
        expect = self.write_expect([{"id": "a", "old": "1", "new": "3", "cause": "unknown"}])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2"}))
        self.assertEqual(code, rr.EXIT_REFUSED)
        self.assertEqual(self.manifest.read_bytes(), original)

    def test_drift_is_refused_when_live_has_an_extra_change(self):
        original = self.write_manifest([self.pin("a", "1", generator="g0"), self.pin("b", "5", generator="g0")])
        expect = self.write_expect([{
            "id": "a", "old": "1", "new": "2", "cause": "generator-change",
            "generator": ["g0", "g1"],
        }])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2", "b": "6"}))
        self.assertEqual(code, rr.EXIT_REFUSED)
        self.assertEqual(self.manifest.read_bytes(), original)

    def test_unknown_cause_is_refused_even_when_the_expect_lists_it(self):
        original = self.write_manifest([self.pin("a", "1")])
        expect = self.write_expect([{"id": "a", "old": "1", "new": "2", "cause": "unknown"}])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2"}))
        self.assertEqual(code, rr.EXIT_REFUSED)
        self.assertEqual(self.manifest.read_bytes(), original)

    def test_formula_change_is_classified_when_generator_matches(self):
        self.write_manifest([self.pin("a", "1", formula="f0")])
        code, out = self.run_main(["--check"], _extractors({"a": "2"}))
        self.assertEqual(code, rr.EXIT_PENDING)
        self.assertIn("formula-change", out)
        self.assertIn("formula f0 -> f1", out)

    def test_version_move_alone_is_a_change_and_is_in_the_diff(self):
        # Value unchanged, generator moved: the re-stamp must be visible in the approved diff.
        self.write_manifest([self.pin("a", "1", generator="g0")])
        code, out = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_PENDING)
        self.assertIn("generator-change", out)
        self.assertIn("generator g0 -> g1", out)

    def test_leaf_and_generator_move_both_show_in_the_diff(self):
        # F3: the cause is yaml-leaf, but the generator move must still be in the approved entry.
        (self.root / "data.json").write_text(json.dumps({"x": {"v": 5}}), encoding="utf-8")
        leaf = {"file": "data.json", "path": ["x", "v"], "recorded": 4}
        self.write_manifest([self.pin("a", "1", generator="g0", leaf=leaf)])
        expect_wrong = self.write_expect([{
            "id": "a", "old": "1", "new": "1", "cause": "yaml-leaf", "leaf_diff": {"before": 4, "after": 5},
        }])
        code, _ = self.run_main(["--apply", "--expect", str(expect_wrong)], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_REFUSED)

        expect_right = self.write_expect([{
            "id": "a", "old": "1", "new": "1", "cause": "yaml-leaf",
            "leaf_diff": {"before": 4, "after": 5}, "generator": ["g0", "g1"],
        }])
        code, _ = self.run_main(["--apply", "--expect", str(expect_right)], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_OK)

    def test_expect_and_digest_together_is_an_error(self):
        self.write_manifest([self.pin("a", "1")])
        expect = self.write_expect([])
        code, _ = self.run_main(["--apply", "--expect", str(expect), "--expect-digest", "ab"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_digest_mode_applies_only_the_exact_diff(self):
        self.write_manifest([self.pin("a", "1", generator="g0")])
        changes = [{"id": "a", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"]}]
        digest = rr.diff_digest(changes)
        self.assertEqual(
            self.run_main(["--apply", "--expect-digest", "0" * 64], _extractors({"a": "2"}))[0],
            rr.EXIT_REFUSED,
        )
        self.assertEqual(
            self.run_main(["--apply", "--expect-digest", digest], _extractors({"a": "2"}))[0],
            rr.EXIT_OK,
        )
        self.assertEqual(self.load_manifest()["pins"][0]["expected"], "2")

    def test_no_changes_writes_nothing(self):
        original = self.write_manifest([self.pin("a", "1")])
        expect = self.write_expect([])
        code, out = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_PENDING)
        self.assertIn("nothing written", out)
        self.assertEqual(self.manifest.read_bytes(), original)

    def test_non_canonical_manifest_is_refused_and_rows_outside_the_diff_are_untouched(self):
        # F1: a CRLF manifest must not be rewritten by --apply, even for a valid approved diff.
        raw = rr.canonical_json({"schema": 1, "pins": [self.pin("a", "1", generator="g0")]}).replace("\n", "\r\n")
        self.manifest.write_bytes(raw.encode("utf-8"))
        expect = self.write_expect([{
            "id": "a", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"],
        }])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2"}))
        self.assertEqual(code, rr.EXIT_REFUSED)
        self.assertEqual(self.manifest.read_bytes(), raw.encode("utf-8"))

    def test_unsorted_but_otherwise_canonical_manifest_is_refused(self):
        # R1: canonical means pins sorted by id too. --apply must not reorder rows outside the diff.
        raw = rr.canonical_json({"schema": 1, "pins": [self.pin("b", "1"), self.pin("a", "1", generator="g0")]})
        self.manifest.write_bytes(raw.encode("utf-8"))
        expect = self.write_expect([{
            "id": "a", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"],
        }])
        code, out = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2", "b": "1"}))
        self.assertEqual(code, rr.EXIT_REFUSED)
        self.assertEqual(self.manifest.read_bytes(), raw.encode("utf-8"))

    def test_expect_order_does_not_matter(self):
        self.write_manifest([self.pin("a", "1", generator="g0"), self.pin("b", "1", generator="g0")])
        expect = self.write_expect([
            {"id": "b", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"]},
            {"id": "a", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"]},
        ])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2", "b": "2"}))
        self.assertEqual(code, rr.EXIT_OK)

    def test_expect_entry_without_a_string_id_is_an_error(self):
        self.write_manifest([self.pin("a", "1", generator="g0")])
        expect = self.write_expect([{"old": "1", "new": "2"}])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2"}))
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_write_failure_exits_two_and_leaves_the_file(self):
        original = self.write_manifest([self.pin("a", "1", generator="g0")])
        expect = self.write_expect([{
            "id": "a", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"],
        }])
        with mock.patch.object(rr, "write_atomic", side_effect=OSError("read-only directory")):
            code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "2"}))
        self.assertEqual(code, rr.EXIT_ERROR)
        self.assertEqual(self.manifest.read_bytes(), original)


class DeterminismTest(RerecordBase):
    def test_two_applies_from_the_same_inputs_are_byte_identical(self):
        original = self.write_manifest([self.pin("b", "1", generator="g0"), self.pin("a", "1", generator="g0")])
        expect = self.write_expect([
            {"id": "a", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"]},
            {"id": "b", "old": "1", "new": "3", "cause": "generator-change", "generator": ["g0", "g1"]},
        ])
        live = _extractors({"a": "2", "b": "3"})
        self.assertEqual(self.run_main(["--apply", "--expect", str(expect)], live)[0], rr.EXIT_OK)
        first = self.manifest.read_bytes()
        self.manifest.write_bytes(original)
        self.assertEqual(self.run_main(["--apply", "--expect", str(expect)], live)[0], rr.EXIT_OK)
        self.assertEqual(self.manifest.read_bytes(), first)

    def test_output_is_lf_utf8_sorted_and_pins_are_sorted_by_id(self):
        self.write_manifest([self.pin("b", "1", generator="g0"), self.pin("a", "1", generator="g0")])
        expect = self.write_expect([
            {"id": "a", "old": "1", "new": "1", "cause": "generator-change", "generator": ["g0", "g1"]},
            {"id": "b", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"]},
        ])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "1", "b": "2"}))
        self.assertEqual(code, rr.EXIT_OK)
        raw = self.manifest.read_bytes()
        self.assertNotIn(b"\r", raw)
        self.assertTrue(raw.endswith(b"\n"))
        self.assertEqual([p["id"] for p in json.loads(raw.decode("utf-8"))["pins"]], ["a", "b"])

    def test_check_digest_matches_apply_digest(self):
        self.write_manifest([self.pin("a", "1", generator="g0")])
        out = io.StringIO()
        rr.main(["--check", "--manifest", str(self.manifest)], extractors=_extractors({"a": "2"}), root=self.root, out=out)
        reported = out.getvalue().strip().splitlines()[-1].split("digest: ")[1]
        self.assertEqual(
            reported,
            rr.diff_digest([{"id": "a", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"]}]),
        )


class FailureModesTest(RerecordBase):
    def test_extractor_failure_writes_nothing_and_leaves_no_temp_file(self):
        original = self.write_manifest([self.pin("a", "1", generator="g0"), self.pin("b", "1", generator="g0")])

        def boom(pin, root):
            if pin["id"] == "b":
                raise RuntimeError("generator crashed")
            return "2"

        extractors = {"fake": rr.Extractor("fake", "g1", "f1", boom)}
        expect = self.write_expect([{
            "id": "a", "old": "1", "new": "2", "cause": "generator-change", "generator": ["g0", "g1"],
        }])
        code, _ = self.run_main(["--apply", "--expect", str(expect)], extractors)
        self.assertEqual(code, rr.EXIT_ERROR)
        self.assertEqual(self.manifest.read_bytes(), original)
        self.assertEqual(rr.leftover_temp_files(self.manifest), [])

    def test_unregistered_kind_is_an_error(self):
        self.write_manifest([self.pin("a", "1")])
        code, _ = self.run_main(["--check"], {})
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_duplicate_json_key_is_rejected(self):
        self.manifest.write_text(
            '{"schema": 1, "pins": [{"id": "a", "kind": "fake", "expected": "1", '
            '"expected": "2", "generator": "g1", "formula": "f1"}]}',
            encoding="utf-8",
        )
        code, _ = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_duplicate_pin_id_is_rejected(self):
        self.write_manifest([self.pin("a", "1"), self.pin("a", "2")])
        code, _ = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_non_string_kind_is_an_error_not_a_traceback(self):
        # F2: a list kind used to escape as TypeError (exit 1 = "pending").
        row = self.pin("a", "1")
        row["kind"] = ["fake"]
        self.write_manifest([row])
        code, _ = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_non_string_generator_is_an_error(self):
        row = self.pin("a", "1")
        row["generator"] = 3
        self.write_manifest([row])
        code, _ = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_non_object_leaf_is_an_error_not_a_traceback(self):
        self.write_manifest([self.pin("a", "1", leaf="data.json")])
        code, _ = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_ERROR)

    def test_absolute_and_parent_leaf_paths_are_refused(self):
        for bad in ("../outside.json", "/etc/passwd", "C:/x.json"):
            with self.subTest(bad=bad):
                leaf = {"file": bad, "path": ["x"], "recorded": 1}
                self.write_manifest([self.pin("a", "1", leaf=leaf)])
                code, _ = self.run_main(["--check"], _extractors({"a": "1"}))
                self.assertEqual(code, rr.EXIT_ERROR)

    def test_nan_and_infinity_are_rejected(self):
        self.manifest.write_text(
            '{"schema": 1, "pins": [{"id": "a", "kind": "fake", "expected": "1", '
            '"generator": "g1", "formula": "f1", "extra": NaN}]}',
            encoding="utf-8",
        )
        code, _ = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_ERROR)


class YamlLeafTest(RerecordBase):
    def test_leaf_change_is_classified_yaml_leaf_with_a_leaf_diff(self):
        (self.root / "data.json").write_text(json.dumps({"x": {"v": 5}}), encoding="utf-8")
        leaf = {"file": "data.json", "path": ["x", "v"], "recorded": 4}
        self.write_manifest([self.pin("a", "1", leaf=leaf)])
        code, out = self.run_main(["--check"], _extractors({"a": "1"}))
        self.assertEqual(code, rr.EXIT_PENDING)
        self.assertIn("yaml-leaf", out)
        self.assertIn("4 -> 5", out)

        expect = self.write_expect([{
            "id": "a", "old": "1", "new": "1", "cause": "yaml-leaf",
            "leaf_diff": {"before": 4, "after": 5},
        }])
        self.assertEqual(self.run_main(["--apply", "--expect", str(expect)], _extractors({"a": "1"}))[0], rr.EXIT_OK)
        row = self.load_manifest()["pins"][0]
        self.assertEqual(row["leaf"]["recorded"], 5)
        self.assertEqual(row["provenance"]["last_reason"], "yaml-leaf")


class GoldenRenderTest(unittest.TestCase):
    def test_fixed_decimals(self):
        self.assertEqual(rr.render_golden(1.5, 2), "1.50")
        self.assertEqual(rr.render_golden(0.1 + 0.2, 3), "0.300")
        self.assertEqual(rr.render_golden(7, 0), "7")

    def test_rejects_non_finite_bool_and_negative_decimals(self):
        for bad in (float("nan"), float("inf"), True, "1.0"):
            with self.assertRaises(rr.RerecordError):
                rr.render_golden(bad, 2)
        with self.assertRaises(rr.RerecordError):
            rr.render_golden(1.0, -1)


if __name__ == "__main__":
    unittest.main()
