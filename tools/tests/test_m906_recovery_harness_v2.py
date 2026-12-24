"""Unrun contract harness for the exact 35-case recovery ledger."""

import hashlib
import json
import pathlib
import unittest

from m906_recovery_model import Decision, Evidence, recover


LEDGER = pathlib.Path(__file__).parent / "fixtures" / "m906_runner_recovery_cases_03.json"
LEDGER_SHA = "fb5d0acbcddb062ac9e8a4d72839ba6478f7af58b85f7252c09278b6553485c7"

# Crash sites describe where the fixture observes surviving facts. They never
# authorize a retry or alter expected results after an interrupted action.
FAULT_CASES = {
    "scratch_flush": "verified_admission_without_fit_intent",
    "no_clobber_publish": "active_exact_awaits_journal_result",
    "working_snapshot_replace": "new_candidate_exact_fit_result_missing",
    "active_receipt_unlink": "archive_exact_after_active_unlink_crash",
    "result_fsync": "last_journal_row_torn",
}

SCENARIOS = {
    "lock_busy": Evidence("admitted", lock="busy"),
    "windows_unlock_and_body_both_raise": Evidence("admitted", lock="unlock_failed"),
    "complete_prefix_older_than_trusted_checkpoint": Evidence("admitted", journals="rolled_back"),
    "last_journal_row_torn": Evidence("published", journals="torn"),
    "registered_path_id_mismatch": Evidence("admitted", identity=False),
    "reserved_never_launched": Evidence("reservation", attempt="unlaunched"),
    "interrupted_natural_close_missing": Evidence("reservation", attempt="interrupted"),
    "new_game_uid_reuses_interrupted_slot": Evidence("reservation", attempt="restarted"),
    "same_original_valid_unadmitted": Evidence("reservation"),
    "verified_admission_without_fit_intent": Evidence("admitted"),
    "fit_intent_with_receipt_absent": Evidence("fit_intent"),
    "active_exact_awaits_journal_result": Evidence("fit_intent", active="exact"),
    "existing_active_foreign": Evidence("fit_intent", active="foreign"),
    "active_exact_parent_exact": Evidence("published", active="exact"),
    "fitter_refuses_after_resume": Evidence("published", active="exact", fit="refused"),
    "new_candidate_exact_fit_result_missing": Evidence("published", active="exact",
                                                       working="candidate", fit="verified_preview"),
    "candidate_or_working_third_hash": Evidence("published", active="exact", working="foreign"),
    "fit_verified_no_retirement_intent": Evidence("fit_verified", working="candidate"),
    "active_exact_and_archive_absent": Evidence("retire_intent", active="exact"),
    "both_receipts_exact_after_archive_publish_crash": Evidence("retire_intent", active="exact", archive="exact"),
    "retired_foreign_and_active_exact": Evidence("retire_intent", active="exact", archive="foreign"),
    "archive_exact_after_active_unlink_crash": Evidence("retire_intent", archive="exact"),
    "both_receipts_absent": Evidence("retire_intent"),
    "fit_retired_attestation_missing": Evidence("retired", archive="exact"),
    "historical_exact_replay_after_newer_fit": Evidence("retired", archive="exact", attestation=True),
    "duplicate_uid_changed_evidence": Evidence("retired", archive="exact", attestation=True, replay="changed"),
    "distinct_restart_uid_same_terminal_second": Evidence("retired", archive="exact", attestation=True,
                                                         replay="equal_second"),
    "copied_approval_or_missing_manual_word": Evidence("manual_review"),
    "approval_exact_old_accepted_write_interrupted_after_archive": Evidence("promotion_intent",
                                                                             manual_approval=True,
                                                                             rollback="exact"),
    "postimage_exact_before_promotion_result": Evidence("promotion_intent", manual_approval=True,
                                                        rollback="exact", accepted="candidate"),
    "postimage_exact_rollback_archive_missing": Evidence("promotion_intent", manual_approval=True,
                                                         accepted="candidate"),
    "promotion_exact_replay": Evidence("promoted", manual_approval=True, rollback="exact", accepted="candidate"),
    "foreign_stage_record_in_intent_jsonl": Evidence("admitted", journals="foreign_kind"),
    "stage_journal_links_missing_or_wrong_fit_intent_sha": Evidence("admitted", journals="wrong_cross_link"),
}


def complete_happy_path():
    states = (
        Evidence("reservation"),
        Evidence("admitted"),
        Evidence("fit_intent"),
        Evidence("published", active="exact"),
        Evidence("published", active="exact", working="candidate", fit="verified_preview"),
        Evidence("fit_verified", working="candidate"),
        Evidence("retire_intent", working="candidate", active="exact"),
    )
    operations = tuple(operation for state in states for operation in recover(state).operations)
    # A complete, independently attested terminal seal is the final durable
    # prerequisite. These are modeled dispositions, not file or game actions.
    return Decision("ACK_COMPLETED", (*operations, "record_final_attestation", "acknowledge"),
                    advance_batch=True)


class RecoveryHarness(unittest.TestCase):
    def ledger(self):
        raw = LEDGER.read_bytes()
        self.assertEqual(hashlib.sha256(raw).hexdigest(), LEDGER_SHA)
        data = json.loads(raw)
        self.assertEqual((data["kind"], data["version"]), ("m906_runner_recovery_cases", 2))
        return data

    def test_every_case_matches_the_reviewed_contract(self):
        cases = self.ledger()["cases"]
        self.assertEqual(len(cases), 35)
        self.assertEqual({row["case_id"] for row in cases},
                         {*SCENARIOS, "happy_path_verified_fit_retired_and_attested"})
        for case in cases:
            with self.subTest(case=case["case_id"]):
                state = SCENARIOS.get(case["case_id"])
                result = recover(state) if state is not None else complete_happy_path()
                self.assertEqual((result.action, result.operations, result.accepted_write,
                                  result.advance_batch, result.automatic_restart),
                                 (case["action"], tuple(case["allowed_actions"]), case["accepted_write"],
                                  case["advance_batch"], case["automatic_restart"]))

    def test_declared_fault_points_map_to_pre_ack_states(self):
        data = self.ledger()
        self.assertEqual(set(data["fault_injection"]), set(FAULT_CASES))
        for fault, case in FAULT_CASES.items():
            with self.subTest(fault=fault):
                outcome = recover(SCENARIOS[case])
                self.assertFalse(outcome.automatic_restart)
                self.assertFalse(outcome.accepted_write)
                self.assertFalse(outcome.advance_batch)
                self.assertNotIn("fit_original_at_most_once", outcome.operations)
