"""M9.06 slice 4 synthetic preview and approval fixtures."""

import hashlib
import pathlib
import unittest
from copy import deepcopy
from dataclasses import replace

from test_validate_learn_all_receipt_m906_v2 import sealed

import fit_learn_all as fitter
import m906_fit_approval as review
import validate_learn_all_receipt_v2 as admission
from m906_candidate_custody import FitBinding
from m906_publication_intent_v2 import FitIntent


def sha(raw):
    return hashlib.sha256(raw).hexdigest()


class FitApprovalTests(unittest.TestCase):
    def setUp(self):
        facts = sealed()
        receipt = admission.prepare_receipt(**facts)
        job = admission.classify_receipt(**facts, receipt=receipt, slot_id="a", attempt_number=1, completed=())
        parent = fitter.Table()
        parent.personalities["steady"] = {"army.engage_line_permille": fitter.Axes()}
        trial = deepcopy(parent)
        trial.games[job.plan.game_uid] = job.seq
        trial.last_seq = job.seq
        self.uid = job.plan.game_uid
        self.job = job
        self.parent = parent
        self.trial = trial
        self.catalog = b"sealed admission record"
        self.tool = b"reviewed fitter artifact"
        old = fitter.write_text(parent).encode("utf-8")
        new = fitter.write_text(trial).encode("utf-8")
        self.fit = FitBinding(pathlib.Path.cwd() / "learn_all.yaml", pathlib.Path.cwd() / "logs",
                              job, sha(old), sha(new), sha(receipt))
        self.intent = FitIntent("campaign", job.slot_id, "job", self.uid, job.seq, sha(self.catalog),
                                sha(receipt), sha(old), sha(new), sha(old), sha(self.tool))
        self.inputs = dict(intent_sha256="12" * 32, admission_record=self.catalog,
                           working_parent=old, candidate=new, fitter_bytes=self.tool,
                           evidence_manifest=b"approved evidence", expected_applied=frozenset())

    def preview(self, **changes):
        return review.verify_fit_preview(self.fit, self.intent, **{**self.inputs, **changes})

    def preview_for(self, table, keys):
        raw = fitter.write_text(table).encode("utf-8")
        fit = replace(self.fit, candidate_sha256=sha(raw))
        intent = replace(self.intent, candidate_sha256=sha(raw))
        return review.verify_fit_preview(fit, intent, **{**self.inputs, "candidate": raw,
                                                        "expected_applied": frozenset(keys)})

    def test_exact_manual_record_returns_the_exact_candidate_binding(self):
        preview = self.preview()
        approval = review.ManualApproval(review.preview_sha256(preview), "reviewer", "2026-12-20T12:00:00Z")
        raw = review.approval_bytes(approval)
        self.assertEqual(raw, review.approval_bytes(approval))
        self.assertIs(review.reviewed_binding(preview, raw, approved_sha256=sha(raw), reviewer_id="reviewer"),
                      self.fit)

    def test_preview_fails_when_bound_bytes_change(self):
        for name in ("admission_record", "working_parent", "candidate", "fitter_bytes"):
            with self.subTest(name=name), self.assertRaisesRegex(review.Refused, "SHA-256 mismatch"):
                self.preview(**{name: b"replaced"})

    def test_stale_reviewer_preview_and_noncanonical_approval_are_held(self):
        preview = self.preview()
        raw = review.approval_bytes(
            review.ManualApproval(review.preview_sha256(preview), "reviewer", "2026-12-20T12:00:00Z")
        )
        with self.assertRaisesRegex(review.Refused, "reviewer or preview mismatch"):
            review.reviewed_binding(preview, raw, approved_sha256=sha(raw), reviewer_id="other")
        with self.assertRaisesRegex(review.Refused, "reviewer or preview mismatch"):
            review.reviewed_binding(self.preview(evidence_manifest=b"new evidence"), raw,
                                    approved_sha256=sha(raw), reviewer_id="reviewer")
        with self.assertRaisesRegex(review.Refused, "SHA-256 mismatch"):
            review.reviewed_binding(preview, raw + b"\n", approved_sha256=sha(raw), reviewer_id="reviewer")
        with self.assertRaisesRegex(review.Refused, "noncanonical"):
            review.reviewed_binding(preview, raw + b"\n", approved_sha256=sha(raw + b"\n"),
                                    reviewer_id="reviewer")

    def test_timestamp_is_explicit_valid_utc(self):
        with self.assertRaisesRegex(review.Refused, "timestamp"):
            review.approval_bytes(review.ManualApproval("ab" * 32, "reviewer", "2026-02-31T12:00:00Z"))

    def test_applied_delta_must_be_exact_and_game_bound(self):
        key = self.uid + "|steady|army.engage_line_permille"
        self.trial.applied.add(key)
        with self.assertRaisesRegex(review.Refused, "Applied delta mismatch"):
            self.preview_for(self.trial, ())
        self.assertEqual(self.preview_for(self.trial, (key,)).added_applied, (key,))
        with self.assertRaisesRegex(review.Refused, "expected Applied scope"):
            self.preview(expected_applied=frozenset({"other|steady|army.engage_line_permille"}))

    def test_no_step_fit_cannot_change_estimates_or_add_another_game(self):
        self.trial.personalities["steady"]["army.engage_line_permille"].global_ += 1
        with self.assertRaisesRegex(review.Refused, "no-step fit changed"):
            self.preview_for(self.trial, ())
        self.trial.games["44444444-5555-4666-8777-888888888888"] = 1
        with self.assertRaisesRegex(review.Refused, "exactly the admitted game"):
            self.preview_for(self.trial, ())
