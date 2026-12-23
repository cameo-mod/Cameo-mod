"""M9.06 synthetic handoff across the four offline slices and recovery model."""

import pathlib
import tempfile
import unittest
from dataclasses import replace

import test_validate_learn_all_receipt_m906_v2 as inputs

import fit_learn_all as fitter
import m906_candidate_custody as custody
import m906_fit_approval as review
import m906_publication_intent_v2 as journal
import m906_recovery_model as recovery
import m906_candidate_preview as candidate_preview


class OfflinePipelineTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = pathlib.Path(scratch.name).resolve()
        self.logs = self.root / "logs"
        self.logs.mkdir()
        self.accepted = self.root / "learn_all.yaml"
        self.parent = fitter.write_text(fitter.Table()).encode()
        self.accepted.write_bytes(self.parent)
        (self.root / "publication.lock").write_bytes(b"M9.06 publication lock v1\n")
        self.intents = self.root / "intent.jsonl"
        self.intents.write_bytes(b"")
        self.domain = journal.Domain(self.root, self.identity(self.root / "publication.lock"),
                                     self.identity(self.intents))
        self.facts = inputs.sealed()
        self.receipt = inputs.gate.prepare_receipt(**self.facts)
        self.admission_record = b"synthetic protected admission record"
        self.fitter_pin = b"synthetic reviewed fitter pin"
        self.evidence = b"synthetic reviewed fit evidence"

    @staticmethod
    def identity(path):
        status = path.stat()
        return status.st_dev, status.st_ino

    def classify(self, completed=(), attempt=1):
        return inputs.gate.classify_receipt(**self.facts, receipt=self.receipt, slot_id="first",
                                             attempt_number=attempt, completed=completed)

    def draft(self, completed=(), attempt=1, **overrides):
        args = dict(self.facts, receipt=self.receipt, working_parent=self.parent,
                    expected_parent_sha256=inputs.digest(self.parent), slot_id="first",
                    attempt_number=attempt, completed=completed)
        return candidate_preview.prepare_candidate(**(args | overrides))

    def test_private_candidate_rejects_bad_parent_and_equal_second(self):
        with self.assertRaisesRegex(inputs.gate.Refused, "SHA-256 mismatch"):
            self.draft(expected_parent_sha256="0" * 64)
        parent = fitter.parse_text_strict(self.parent.decode())
        parent.games["older-game"] = self.classify().seq
        parent.last_seq = self.classify().seq
        bound = fitter.write_text(parent).encode()
        with self.assertRaisesRegex(inputs.gate.Refused, "above the working parent's LastSeq"):
            self.draft(working_parent=bound, expected_parent_sha256=inputs.digest(bound))
        self.assertEqual(self.accepted.read_bytes(), self.parent)
        self.assertEqual(list(self.logs.iterdir()), [])

    def test_receipt_intent_fit_custody_and_manual_record_chain(self):
        self.assertEqual(recovery.recover(recovery.Evidence("reservation")).operations,
                         ("append_admission",))
        job = self.classify()
        self.assertEqual(recovery.recover(recovery.Evidence("admitted")).operations,
                         ("isolated_preview", "append_fit_intent"))
        draft = self.draft()
        self.assertEqual(draft.job, job)
        self.assertEqual(draft.working_parent_sha256, inputs.digest(self.parent))
        candidate, applied = draft.candidate, draft.added_applied
        self.assertEqual(len(applied), 2)
        self.assertEqual(self.accepted.read_bytes(), self.parent)
        self.assertEqual(list(self.logs.iterdir()), [])
        digest = inputs.digest
        binding = custody.FitBinding(self.accepted, self.logs, job, digest(self.parent),
                                     digest(candidate), digest(self.receipt))
        intent = journal.FitIntent(
            campaign="campaign", slot=job.slot_id, job="fit-first", game_uid=job.plan.game_uid,
            seq=job.seq, admission_sha256=digest(self.admission_record), receipt_sha256=binding.receipt_sha256,
            working_parent_sha256=digest(self.parent), candidate_sha256=binding.candidate_sha256,
            accepted_sha256=binding.accepted_sha256, fitter_sha256=digest(self.fitter_pin),
        )

        with journal.publication_lock(self.domain) as locked:
            recorded = locked.record(intent)
            self.assertTrue(recorded.appended)
            binding.active_receipt.write_bytes(job.receipt)
            self.assertEqual(custody.publish_candidate(binding, candidate), binding.candidate)
            fit_state = recovery.Evidence("published", active="exact", working="candidate",
                                          fit="verified_preview")
            self.assertEqual(recovery.recover(fit_state).operations, ("append_fit_result",))
            arguments = dict(intent_sha256=recorded.record_sha256, admission_record=self.admission_record,
                             working_parent=self.parent, candidate=binding.candidate.read_bytes(),
                             fitter_bytes=self.fitter_pin, evidence_manifest=self.evidence,
                             expected_applied=applied)
            with self.assertRaisesRegex(review.Refused, "candidate SHA-256 mismatch"):
                review.verify_fit_preview(binding, intent, **{**arguments, "candidate": candidate + b"\n"})
            preview = review.verify_fit_preview(binding, intent, **arguments)
            self.assertEqual(set(preview.added_applied), applied)
            self.assertEqual(custody.retire_receipt(binding), binding.retired_receipt)
            self.assertEqual(binding.retired_receipt.read_bytes(), self.receipt)
            self.assertFalse(binding.active_receipt.exists())
            retired = recovery.Evidence("retired", archive="exact")
            self.assertFalse(recovery.recover(retired).advance_batch)
            terminal = recovery.recover(replace(retired, attestation=True))
            self.assertEqual(terminal.action, "ACK_NO_OP")
            self.assertTrue(terminal.advance_batch)
            self.assertFalse(terminal.accepted_write)

        manual = review.ManualApproval(review.preview_sha256(preview), "reviewer", "2026-12-20T12:00:00Z")
        approval = review.approval_bytes(manual)
        verified = review.reviewed_binding(preview, approval, approved_sha256=digest(approval),
                                            reviewer_id="reviewer")
        self.assertEqual(verified, binding)
        self.assertEqual(self.accepted.read_bytes(), self.parent)
        self.assertFalse(binding.retired_snapshot.exists())
        self.assertIsNone(self.draft(completed=(job,)))
        with self.assertRaisesRegex(inputs.gate.Refused, "restarted"):
            self.classify(completed=(job,), attempt=2)
        journal_bytes = self.intents.read_bytes()
        with journal.publication_lock(self.domain) as locked:
            replay = locked.record(intent)
        self.assertFalse(replay.appended)
        self.assertEqual(replay.record_sha256, recorded.record_sha256)
        self.assertEqual(self.intents.read_bytes(), journal_bytes)
