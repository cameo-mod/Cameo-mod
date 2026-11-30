import contextlib
import copy
import hashlib
import io
import json
import pathlib
import tempfile
import unittest

from tools.ai import ab_summary, capture_provenance, insurance_summary as subject


def fixture():
    base = dict(schema="cameo-insurance", version=1, game_uid="fixture", slot=1, difficulty="hard",
                faction="td_nod", complete=True, income_basis=subject.BASIS, timestep=1)
    return [dict(base, seq=0, tick=0, kind="start", reason="none", requested=0, credited=0,
                 cumulative=0, income=None, income_share=None),
            dict(base, seq=1, tick=1, kind="payout", reason="dynamic_rescue", requested=20, credited=20,
                 cumulative=20, income=None, income_share=None),
            dict(base, seq=2, tick=10, kind="end", reason="none", requested=0, credited=0,
                 cumulative=20, income=100, income_share=0.2)]


class InsuranceSummaryTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.path = pathlib.Path(self.tmp.name) / "cameo-ai-insurance-fixture.jsonl"

    def _bind(self):
        # Scoreable test provenance: unbound fixtures fail closed at gated sinks.
        uids = set()
        for f in pathlib.Path(self.tmp.name).rglob("*.jsonl"):
            uids |= capture_provenance.file_game_uids(f)
        capture_provenance.write_provenance(
            pathlib.Path(self.tmp.name), capture_kind="match_batch",
            scoreable=True, game_uids=sorted(uids))

    def write(self, rows):
        self.path.write_text("".join(json.dumps(r) + "\n" for r in rows), encoding="utf-8")
        self._bind()

    def test_valid_totals_and_each_reason(self):
        for reason in subject.REASONS:
            rows = fixture()
            rows[1]["reason"] = reason
            self.write(rows)
            result = subject.read(self.path)[0]
            self.assertEqual((result["total"], result["income"], result["share"]), (20, 100, .2))
            self.assertEqual(result["reasons"], {reason: 20})

    def test_missing_truncated_late_and_incomplete_are_unknown(self):
        self.assertEqual(subject.read(self.path)[0]["status"], "UNKNOWN")
        for rows in (fixture()[:-1], fixture()[1:], [dict(r, complete=False) for r in fixture()]):
            self.write(rows)
            self.assertEqual(subject.read(self.path)[0]["status"], "UNKNOWN")
        self.write(fixture())
        self.path.write_bytes(self.path.read_bytes()[:-1])
        self.assertEqual(subject.read(self.path)[0]["status"], "UNKNOWN")

    def test_changed_identity_sequence_totals_and_nonfinite_share_are_unknown(self):
        for index, field, value in ((1, "seq", 3), (1, "slot", 2), (1, "cumulative", 21),
                                    (2, "income_share", float("nan")), (2, "income", 19),
                                    (2, "faction", "changed"), (2, "complete", 1), (0, "version", True),
                                    (1, "credited", 1 << 64), (2, "income_share", 10 ** 400)):
            rows = fixture()
            rows[index][field] = value
            self.write(rows)
            self.assertEqual(subject.read(self.path)[0]["status"], "UNKNOWN", field)

    def test_counted_drop_is_reported_incomplete_not_a_crash(self):
        # SPK-01: a "dropped" terminal (complete false, credited 0) is counted and UNKNOWN with the count.
        rows = fixture()[:2]
        rows.append(dict(rows[1], seq=2, tick=10, kind="dropped", reason="row_budget", requested=3,
                         credited=0, cumulative=50, complete=False, income=None, income_share=None))
        self.write(rows)
        result = subject.read(self.path)
        self.assertEqual(result[0]["status"], "UNKNOWN")
        self.assertIn("3 rows dropped", result[0]["path"])

    def test_dropped_row_that_claims_complete_or_credits_is_unknown_without_count(self):
        base = fixture()[:2]
        bad = dict(base[1], seq=2, tick=10, kind="dropped", reason="row_budget", requested=3,
                   credited=0, cumulative=50, complete=False, income=None, income_share=None)
        for field, value in (("complete", True), ("credited", 1), ("reason", "none")):
            rows = base + [dict(bad, **{field: value})]
            self.write(rows)
            result = subject.read(self.path)[0]
            self.assertEqual(result["status"], "UNKNOWN", field)
            self.assertEqual(result["path"], str(self.path), field)

    def test_duplicates_and_bounds_fail_closed(self):
        self.write(fixture())
        self.path.write_text(self.path.read_text().replace('"slot": 1', '"slot": 1, "slot": 1'), encoding="utf-8")
        self.assertEqual(subject.read(self.path)[0]["status"], "UNKNOWN")
        self.path.write_bytes(b" " * (subject.MAX_LINE + 1) + b"\n")
        self.assertEqual(subject.read(self.path)[0]["status"], "UNKNOWN")
        self.write(fixture())
        duplicate = self.path.with_name("cameo-ai-insurance-copy.jsonl")
        duplicate.write_bytes(self.path.read_bytes())
        self._bind()
        self.assertTrue(all(r["status"] == "UNKNOWN" for r in subject.summaries([self.tmp.name])))

    def test_zero_recorded_is_distinct_from_missing_and_timestep_filters(self):
        rows = [fixture()[0], fixture()[2]]
        rows[1].update(seq=1, cumulative=0, income=0, income_share=None)
        self.write(rows)
        self.assertEqual(subject.read(self.path)[0]["total"], 0)
        self.assertEqual(list(subject.summaries([self.tmp.name], 10)), [])

    def test_ab_summary_prints_insurance_without_changing_match_records(self):
        self.write(fixture())
        before = self.path.read_bytes()
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(ab_summary.main([self.tmp.name]), 0)
        self.assertIn("20 insurance credits / 100 income (20.00%)", out.getvalue())
        self.assertEqual(before, self.path.read_bytes())

    def test_earned_minus_insurance_is_reported_and_labelled_not_natural_income(self):
        # CP14: the engine Earned ledger counts production refunds, so income is not natural income; the reader says so
        # and reports the residual per bot without touching the stream or the schema-1 basis string.
        self.write(fixture())
        result = subject.read(self.path)[0]
        self.assertEqual(result["earned_minus_insurance"], 80)
        self.assertEqual(result["income"] - result["total"], result["earned_minus_insurance"])
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(ab_summary.main([self.tmp.name]), 0)
        text = out.getvalue()
        self.assertIn("earned minus insurance 80 (not natural income: refunds and other grants included)", text)
        self.assertIn("production refunds and other grants ARE counted in Earned", text)
        self.assertNotIn("starting cash/refunds excluded", text)
        self.assertEqual(subject.BASIS, "engine_earned_delta_excludes_starting_cash_and_refunds", "the pinned producer label is unchanged")

    def test_zero_income_has_a_zero_residual(self):
        rows = [fixture()[0], fixture()[2]]
        rows[1].update(seq=1, cumulative=0, income=0, income_share=None)
        self.write(rows)
        self.assertEqual(subject.read(self.path)[0]["earned_minus_insurance"], 0)

    def test_actual_csharp_generated_schema_file(self):
        root = pathlib.Path(__file__).resolve().parents[2]
        pointer = root / "engine/bin/insurance-fixture-path.txt"
        self.assertTrue(pointer.exists(), "run focused InsuranceTelemetry C# tests first")
        path = pathlib.Path(pointer.read_text().strip())
        before = hashlib.sha256(path.read_bytes()).hexdigest()
        result = subject.read(path)[0]
        self.assertEqual((result["status"], result["total"], result["income"]), ("RECORDED", 20, 100))
        self.assertEqual(before, hashlib.sha256(path.read_bytes()).hexdigest())

    def test_yaml_mount_and_legacy_settings_preserved(self):
        root = pathlib.Path(__file__).resolve().parents[2]
        player = (root / "mods/cameo/rules/player.yaml").read_text(encoding="utf-8")
        block = player.split("\tInsuranceCashTrickler@secondaryinsurance:\n", 1)[1].split("\tGrantConditionOnPlayerTotalCash:", 1)[0]
        self.assertIn("\t\tInterval: 1\n\t\tAmount: 1\n\t\tShowTicks: False\n", block)
        self.assertIn("RequiresCondition: secondaryinsurance && nobase && !genericbot", block)
        self.assertIn("\tCashTrickler@comeback:\n", player)
        world = (root / "mods/cameo/rules/world.yaml").read_text(encoding="utf-8")
        self.assertEqual(world.count("\tInsuranceTelemetry:\n"), 1)


if __name__ == "__main__":
    unittest.main()
