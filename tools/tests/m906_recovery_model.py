"""Offline reference model, not an M9.06 runner or recovery implementation."""

from dataclasses import dataclass


@dataclass(frozen=True)
class Evidence:
    stage: str
    lock: str = "held"
    identity: bool = True
    journals: str = "verified"
    attempt: str = "valid"
    working: str = "parent"
    accepted: str = "parent"
    active: str = "absent"
    archive: str = "absent"
    rollback: str = "absent"
    fit: str = "unstarted"
    attestation: bool = False
    manual_approval: bool = False
    replay: str = "exact"


@dataclass(frozen=True)
class Decision:
    action: str
    operations: tuple = ()
    advance_batch: bool = False
    automatic_restart: bool = False

    @property
    def accepted_write(self):
        return "replace_accepted_with_exact_candidate" in self.operations


def recover(state):
    if state.lock == "busy":
        return Decision("HOLD_LOCK")
    if state.lock != "held":
        return Decision("HOLD_REVALIDATE_CHECKPOINT")
    if not state.identity:
        return Decision("HOLD_IDENTITY")
    if state.journals != "verified":
        return Decision("HOLD_JOURNAL")
    if state.working == "foreign" or state.accepted == "foreign":
        return Decision("HOLD_BYTES")
    if state.active == "foreign" or state.archive == "foreign":
        return Decision("HOLD_RECEIPT")

    if state.stage == "reservation":
        if state.attempt == "unlaunched":
            return Decision("HOLD_RESERVED")
        if state.attempt != "valid":
            return Decision("REFUSE_ORIGINAL_SLOT")
        return Decision("REVALIDATE_AND_ADMIT", ("append_admission",))
    if state.stage == "admitted":
        return Decision("PREVIEW_AND_RECORD_INTENT", ("isolated_preview", "append_fit_intent"))
    if state.stage == "fit_intent":
        if state.active == "absent":
            return Decision("PUBLISH_EXACT_ACTIVE", ("publish_active", "append_receipt_publication"))
        return Decision("RECORD_PUBLICATION_ONLY", ("append_receipt_publication",))
    if state.stage == "published":
        if state.active != "exact":
            return Decision("HOLD_BYTES")
        if state.fit == "refused":
            return Decision("HOLD_FIT_RESULT", ("append_fit_refusal",))
        if state.working == "candidate" and state.fit == "verified_preview":
            return Decision("RECORD_FIT_ONLY", ("append_fit_result",))
        if state.working == "parent":
            return Decision("RESUME_ORIGINAL_FIT", ("fit_original_at_most_once",))
        return Decision("HOLD_BYTES")
    if state.stage == "fit_verified":
        return Decision("RECORD_RETIREMENT_INTENT", ("append_retirement_intent",))
    if state.stage == "retire_intent":
        ending = ("verify_archive", "remove_exact_active", "append_retirement_result")
        if state.active == "exact":
            if state.archive == "absent":
                return Decision("ARCHIVE_EXACT_RECEIPT", ("publish_archive", *ending))
            return Decision("REMOVE_EXACT_ACTIVE", ending)
        if state.archive == "exact":
            return Decision("RECORD_RETIREMENT_ONLY", ("verify_archive", "append_retirement_result"))
        return Decision("HOLD_RECEIPT")
    if state.stage == "retired":
        if not state.attestation:
            return Decision("RECOVER_EVIDENCE_ONLY")
        if state.replay == "changed":
            return Decision("HOLD_DUPLICATE_UID")
        if state.replay == "equal_second":
            return Decision("HOLD_EQUAL_SECOND_SEQ")
        return Decision("ACK_NO_OP", advance_batch=True)
    if state.stage == "manual_review":
        return Decision("HOLD_MANUAL")
    if state.stage in ("promotion_intent", "promoted"):
        if not state.manual_approval:
            return Decision("HOLD_MANUAL")
        if state.rollback != "exact":
            return Decision("HOLD_ROLLBACK_EVIDENCE")
        if state.accepted == "candidate":
            if state.stage == "promoted":
                return Decision("ACK_NO_OP")
            return Decision("RECORD_PROMOTION_ONLY", ("verify_archive", "append_promotion_result"))
        if state.stage == "promotion_intent" and state.accepted == "parent":
            return Decision("RETRY_MANUAL_REPLACEMENT", (
                "verify_archive", "replace_accepted_with_exact_candidate", "append_promotion_result"
            ))
        return Decision("HOLD_BYTES")
    raise AssertionError(f"unmodeled durable stage {state.stage}")
