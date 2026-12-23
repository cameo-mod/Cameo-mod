"""Offline coverage of the manual DEV controller and its interruption boundary."""
import tempfile
import unittest
from dataclasses import replace
from pathlib import Path
from unittest.mock import patch

import test_validate_learn_all_receipt_m906_v2 as inputs
import run_learn_all_job as runner


def file_id(path):
    info = path.stat()
    return info.st_dev, info.st_ino


class PrivateCandidateJobTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.logs = self.root / "logs"
        self.logs.mkdir()
        lock = self.root / "publication.lock"
        lock.write_bytes(b"M9.06 publication lock v1\n")
        journal = self.root / "intent.jsonl"
        journal.write_bytes(b"")
        self.domain = runner.journal.Domain(self.root, file_id(lock), file_id(journal))
        self.facts = inputs.sealed()
        self.plan, self.end = self.facts["plan"], self.facts["end"]
        self.active = self.logs / "learn_all_receipt.json"
        self.stage = self.root / "stage.jsonl"
        self.snapshot = self.root / "learn_all.yaml"
        self.parent = runner.fitter.write_text(runner.fitter.Table()).encode("utf-8")
        self.snapshot.write_bytes(self.parent)
        (self.logs / "cameo-ai-matches.jsonl").write_bytes(self.facts["matches"])
        (self.logs / f"learn_all_exposure_{self.plan.game_uid}.jsonl").write_bytes(self.facts["exposure"])
        self.receipt = inputs.gate.prepare_receipt(**self.facts)
        self.manifest = b"fixture manifest"
        self.ack = b"fixture explicit USER ACK\nmanifest_sha256=" + inputs.digest(self.manifest).encode("ascii") + b"\n"
        self.approved = runner.ApprovedAttempt(
            "campaign", "slot", 1, inputs.digest(self.ack), inputs.digest(self.manifest),
            inputs.digest(self.parent), inputs.digest(Path(runner.fitter.__file__).read_bytes()),
            (self.plan.game_uid, self.plan.load_seq, self.end.session_start),
            self.end.matches_sha256, self.end.exposure_sha256,
        )

    def submit(self, ack=None, authority=None, manifest=None):
        return runner.submit(self.domain, self.approved if authority is None else authority, self.plan, self.end,
                             user_ack=self.ack if ack is None else ack,
                             manifest=self.manifest if manifest is None else manifest)

    def test_candidate_only_and_exact_redelivery(self):
        self.active.write_bytes(self.receipt)
        result = self.submit()
        self.assertEqual(result.status, "CANDIDATE", result.reason)
        candidate = self.root / f"learn_all.candidate.{result.candidate_sha256}.yaml"
        self.assertEqual(inputs.digest(candidate.read_bytes()), result.candidate_sha256)
        self.assertEqual(self.snapshot.read_bytes(), self.parent)
        self.assertFalse(self.active.exists())
        self.assertEqual(list(self.logs.glob("learn_all_receipt.*.json"))[0].read_bytes(), self.receipt)
        stages = self.stage.read_bytes()
        replay = self.submit()
        self.assertEqual(replay.status, "NO_OP", replay.reason)
        self.assertEqual(replay.candidate_sha256, result.candidate_sha256)
        self.assertEqual(replay.preview_sha256, result.preview_sha256)
        self.assertEqual(self.stage.read_bytes(), stages)

    def test_ack_and_receipt_are_required_before_writing(self):
        self.assertEqual(self.submit().status, "HOLD")
        self.active.write_bytes(self.receipt)
        self.assertEqual(self.submit(ack=b"other approval").status, "HOLD")
        self.assertFalse(self.stage.exists())
        self.assertEqual(self.active.read_bytes(), self.receipt)

    def test_interruption_after_intent_holds_without_automatic_recovery(self):
        self.active.write_bytes(self.receipt)
        with patch.object(runner.custody, "publish_candidate", side_effect=OSError("interrupted")):
            first = self.submit()
        self.assertEqual(first.status, "HOLD")
        self.assertIn("interrupted", first.reason)
        stages = self.stage.read_bytes()
        self.assertIn(b'"phase": "intent"', stages)
        self.assertEqual(self.submit().status, "HOLD")
        self.assertEqual(self.stage.read_bytes(), stages)
        self.assertEqual(self.active.read_bytes(), self.receipt)
        self.assertFalse(list(self.root.glob("learn_all.candidate.*")))

    def test_hash_mismatch_does_not_consume_the_receipt(self):
        self.active.write_bytes(self.receipt)
        for field in ("parent_sha256", "fitter_sha256"):
            with self.subTest(field=field):
                result = self.submit(authority=replace(self.approved, **{field: "0" * 64}))
                self.assertEqual(result.status, "HOLD")
                self.assertIn("SHA-256 mismatch", result.reason)
                self.assertEqual(self.active.read_bytes(), self.receipt)
                self.assertFalse(self.stage.exists())
                self.assertFalse(list(self.root.glob("learn_all.candidate.*")))
                self.assertEqual(self.snapshot.read_bytes(), self.parent)

    def test_exposure_drift_holds_without_a_step(self):
        self.active.write_bytes(self.receipt)
        exposure = self.logs / f"learn_all_exposure_{self.plan.game_uid}.jsonl"
        exposure.write_bytes(self.facts["exposure"] + b"\n")
        result = self.submit()
        self.assertEqual(result.status, "HOLD")
        self.assertIn("SHA-256 mismatch", result.reason)
        self.assertEqual(self.active.read_bytes(), self.receipt)
        self.assertEqual(self.snapshot.read_bytes(), self.parent)
        self.assertFalse(self.stage.exists())

    def test_torn_stage_holds_without_trying_to_recover_it(self):
        torn = b'{"phase": "admitted"'
        self.stage.write_bytes(torn)
        result = self.submit()
        self.assertEqual(result.status, "HOLD")
        self.assertIn("manual reconciliation", result.reason)
        self.assertEqual(self.stage.read_bytes(), torn)
        self.assertFalse(list(self.root.glob("learn_all.candidate.*")))
        self.assertEqual(self.snapshot.read_bytes(), self.parent)

    def test_changed_candidate_cannot_be_returned_on_redelivery(self):
        self.active.write_bytes(self.receipt)
        first = self.submit()
        self.assertEqual(first.status, "CANDIDATE", first.reason)
        candidate = self.root / f"learn_all.candidate.{first.candidate_sha256}.yaml"
        stage = self.stage.read_bytes()
        candidate.write_bytes(b"modified candidate")
        result = self.submit()
        self.assertEqual(result.status, "HOLD")
        self.assertIn("completed candidate or receipt", result.reason)
        self.assertEqual(candidate.read_bytes(), b"modified candidate")
        self.assertEqual(self.stage.read_bytes(), stage)
        self.assertEqual(self.snapshot.read_bytes(), self.parent)

    def test_old_ack_hash_does_not_approve_a_different_manifest(self):
        self.active.write_bytes(self.receipt)
        newer = b"another manifest"
        authority = replace(self.approved, manifest_sha256=inputs.digest(newer))
        result = self.submit(authority=authority, manifest=newer)
        self.assertEqual(result.status, "HOLD")
        self.assertIn("does not uniquely name", result.reason)
        self.assertEqual(self.active.read_bytes(), self.receipt)
        self.assertFalse(self.stage.exists())

    def test_two_manifest_lines_are_refused_even_when_one_is_correct(self):
        self.active.write_bytes(self.receipt)
        ack = self.ack + b"manifest_sha256=" + b"0" * 64 + b"\n"
        result = self.submit(ack=ack, authority=replace(self.approved, ack_sha256=inputs.digest(ack)))
        self.assertEqual(result.status, "HOLD")
        self.assertIn("does not uniquely name", result.reason)
        self.assertFalse(self.stage.exists())

    def test_private_domain_cannot_be_the_accepted_snapshot_folder(self):
        self.active.write_bytes(self.receipt)
        for accepted in (self.snapshot, self.root.parent / "learn_all.yaml"):
            with (self.subTest(accepted=accepted),
                  patch.object(runner.fitter, "DEFAULT_SNAPSHOT", str(accepted)),
                  patch.object(runner.journal, "publication_lock") as lock):
                result = self.submit()
                self.assertEqual(result.status, "HOLD")
                self.assertIn("accepted snapshot folder", result.reason)
                lock.assert_not_called()
        self.assertEqual(self.snapshot.read_bytes(), self.parent)
        self.assertEqual(self.active.read_bytes(), self.receipt)
        self.assertFalse(self.stage.exists())
