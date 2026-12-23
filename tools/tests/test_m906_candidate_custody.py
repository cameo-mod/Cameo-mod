"""M9.06 slice 2 synthetic file-custody fixtures, in temporary directories."""

import hashlib
import pathlib
import tempfile
import unittest
from copy import deepcopy
from dataclasses import replace
from unittest.mock import patch

from test_validate_learn_all_receipt_m906_v2 import sealed

import fit_learn_all as fitter
import m906_candidate_custody as custody
import validate_learn_all_receipt_v2 as gate


def sha(data):
    return hashlib.sha256(data).hexdigest()


def snapshot(table):
    return fitter.write_text(table).encode("utf-8")


class CandidateCustodyTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = pathlib.Path(tmp.name).resolve()
        accepted = root / "learn_all.yaml"
        logs = root / "logs"
        logs.mkdir()

        inputs = sealed()
        receipt = gate.prepare_receipt(**inputs)
        job = gate.classify_receipt(**inputs, receipt=receipt, slot_id="a", attempt_number=1, completed=())
        old = fitter.Table()
        old.games["11111111-2222-4333-8444-555555555555"] = 1
        old.last_seq = 1
        old.personalities["steady"] = {"army.engage_line_permille": fitter.Axes()}
        new = deepcopy(old)
        new.games[job.plan.game_uid] = job.seq
        new.last_seq = job.seq

        self.old = snapshot(old)
        self.new = snapshot(new)
        self.receipt = receipt
        self.fit = custody.FitBinding(accepted, logs, job, sha(self.old), sha(self.new), sha(receipt))
        self.fit.accepted.write_bytes(self.old)
        self.fit.active_receipt.write_bytes(receipt)

    def publish_and_retire(self):
        self.assertEqual(custody.publish_candidate(self.fit, self.new), self.fit.candidate)
        self.assertEqual(custody.retire_receipt(self.fit), self.fit.retired_receipt)

    def test_candidate_is_a_sibling_and_receipt_retires_only_after_candidate(self):
        with self.assertRaisesRegex(custody.Refused, "candidate snapshot is missing"):
            custody.retire_receipt(self.fit)
        self.assertEqual(self.fit.active_receipt.read_bytes(), self.receipt)
        self.assertEqual(custody.publish_candidate(self.fit, self.new), self.fit.candidate)
        self.assertEqual(self.fit.candidate.parent, self.fit.accepted.parent)
        self.assertEqual(self.fit.candidate.read_bytes(), self.new)
        self.assertEqual(self.fit.accepted.read_bytes(), self.old)
        self.assertEqual(custody.publish_candidate(self.fit, self.new), self.fit.candidate)
        self.assertEqual(custody.retire_receipt(self.fit), self.fit.retired_receipt)
        self.assertEqual(custody.retire_receipt(self.fit), self.fit.retired_receipt)
        self.assertEqual(self.fit.retired_receipt.read_bytes(), self.receipt)
        self.assertFalse(self.fit.active_receipt.exists())
        self.assertEqual(self.fit.accepted.read_bytes(), self.old)

    def test_bad_receipt_or_fit_hash_never_publishes_candidate(self):
        with self.assertRaisesRegex(custody.Refused, "candidate snapshot SHA-256 mismatch"):
            custody.publish_candidate(self.fit, self.new + b"\n")
        self.fit.active_receipt.write_bytes(self.receipt + b"\n")
        with self.assertRaisesRegex(custody.Refused, "active receipt mismatch"):
            custody.publish_candidate(self.fit, self.new)
        self.assertFalse(self.fit.candidate.exists())
        self.assertEqual(self.fit.accepted.read_bytes(), self.old)

    def test_candidate_must_preserve_history_and_match_game(self):
        arbitrary = fitter.parse_text_strict(self.new.decode("utf-8"))
        arbitrary.games.pop(self.fit.admission.plan.game_uid)
        arbitrary.last_seq = 1
        wrong = snapshot(arbitrary)
        with self.assertRaisesRegex(custody.Refused, "not bound to the admitted game"):
            custody.publish_candidate(replace(self.fit, candidate_sha256=sha(wrong)), wrong)
        arbitrary.games = {self.fit.admission.plan.game_uid: self.fit.admission.seq}
        arbitrary.last_seq = self.fit.admission.seq
        wrong = snapshot(arbitrary)
        with self.assertRaisesRegex(custody.Refused, "loses accepted history"):
            custody.publish_candidate(replace(self.fit, candidate_sha256=sha(wrong)), wrong)

    def test_existing_conflicting_candidate_or_receipt_archive_is_never_replaced(self):
        self.fit.candidate.write_bytes(b"foreign candidate")
        with self.assertRaisesRegex(custody.Refused, "conflicting"):
            custody.publish_candidate(self.fit, self.new)
        self.assertEqual(self.fit.candidate.read_bytes(), b"foreign candidate")
        self.fit.candidate.unlink()
        custody.publish_candidate(self.fit, self.new)
        self.fit.retired_receipt.write_bytes(b"foreign receipt")
        with self.assertRaisesRegex(custody.Refused, "conflicting"):
            custody.retire_receipt(self.fit)
        self.assertEqual(self.fit.active_receipt.read_bytes(), self.receipt)
        self.assertEqual(self.fit.retired_receipt.read_bytes(), b"foreign receipt")

    def test_receipt_recovery_with_both_copies_checks_both(self):
        custody.publish_candidate(self.fit, self.new)
        self.fit.retired_receipt.write_bytes(self.receipt)
        self.fit.active_receipt.write_bytes(b"foreign receipt")
        with self.assertRaisesRegex(custody.Refused, "active receipt mismatch"):
            custody.retire_receipt(self.fit)
        self.assertEqual(self.fit.active_receipt.read_bytes(), b"foreign receipt")
        self.fit.active_receipt.write_bytes(self.receipt)
        self.assertEqual(custody.retire_receipt(self.fit), self.fit.retired_receipt)
        self.assertFalse(self.fit.active_receipt.exists())

    def test_only_exact_manual_approval_installs_and_keeps_rollback_bytes(self):
        self.publish_and_retire()
        changed = replace(self.fit, candidate_sha256="ab" * 32)
        with self.assertRaisesRegex(custody.Refused, "manual approval mismatch"):
            custody.promote_reviewed(self.fit, approval=changed)
        self.assertEqual(self.fit.accepted.read_bytes(), self.old)
        self.assertEqual(custody.promote_reviewed(self.fit, approval=self.fit), self.fit.retired_snapshot)
        self.assertEqual(custody.promote_reviewed(self.fit, approval=self.fit), self.fit.retired_snapshot)
        self.assertEqual(self.fit.retired_snapshot.read_bytes(), self.old)
        self.assertEqual(self.fit.accepted.read_bytes(), self.new)
        self.assertEqual(self.fit.candidate.read_bytes(), self.new)

    def test_manual_approval_refuses_tampered_receipt_candidate_or_parent(self):
        self.publish_and_retire()
        cases = ((self.fit.retired_receipt, self.receipt, "retired receipt mismatch"),
                 (self.fit.candidate, self.new, "candidate snapshot SHA-256 mismatch"),
                 (self.fit.accepted, self.old, "accepted snapshot SHA-256 mismatch"))
        for path, original, reason in cases:
            with self.subTest(path=path.name):
                path.write_bytes(b"changed")
                with self.assertRaisesRegex(custody.Refused, reason):
                    custody.promote_reviewed(self.fit, approval=self.fit)
                self.assertEqual(path.read_bytes(), b"changed")
                self.assertFalse(self.fit.retired_snapshot.exists())
                path.write_bytes(original)

    def test_manual_install_failure_preserves_accepted_and_retry_reuses_archive(self):
        self.publish_and_retire()
        with patch.object(custody.os, "replace", side_effect=OSError("interrupted")):
            with self.assertRaisesRegex(OSError, "interrupted"):
                custody.promote_reviewed(self.fit, approval=self.fit)
        self.assertEqual(self.fit.accepted.read_bytes(), self.old)
        self.assertEqual(self.fit.retired_snapshot.read_bytes(), self.old)
        self.assertEqual(custody.promote_reviewed(self.fit, approval=self.fit), self.fit.retired_snapshot)
        self.assertEqual(self.fit.accepted.read_bytes(), self.new)
