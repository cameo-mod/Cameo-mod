"""M9.06 private Formula A candidate preview from controller-verified evidence.

The caller supplies the original admission inputs and the bound working parent.
This module returns bytes for review. It has no file writer or entrypoint.
"""
import hashlib
import json
from dataclasses import dataclass

import fit_learn_all as fitter
import validate_learn_all_receipt_v2 as admission


@dataclass(frozen=True)
class CandidateDraft:
    job: admission.Admission
    working_parent_sha256: str
    candidate: bytes
    added_applied: frozenset[str]


def prepare_candidate(plan, end, *, matches, exposure, receipt, working_parent,
                      expected_parent_sha256, slot_id, attempt_number, completed):
    """Return a private draft, or None for exact redelivery to verified history."""
    if not isinstance(working_parent, bytes):
        raise admission.Refused("working parent bytes required")
    if hashlib.sha256(working_parent).hexdigest() != expected_parent_sha256:
        raise admission.Refused("working parent SHA-256 mismatch")

    job = admission.classify_receipt(plan, end, matches=matches, exposure=exposure,
                                     receipt=receipt, slot_id=slot_id,
                                     attempt_number=attempt_number, completed=completed)
    if job is None:
        return None

    parent_text = working_parent.decode("utf-8")
    table = fitter.parse_text_strict(parent_text)
    uid = job.plan.game_uid
    if uid in table.games or any(key.startswith(uid + "|") for key in table.applied):
        raise admission.Refused("working parent already contains an unbound game")
    if table.last_seq is not None and job.seq <= table.last_seq:
        raise admission.Refused("game sequence must be above the working parent's LastSeq")

    # Admission already checked and bound these exact immutable exposure bytes.
    rows = [json.loads(line) for line in exposure.split(b"\n") if line.strip()] if exposure else []
    rows, seed_from = fitter.training_inputs(rows)
    expected_applied = fitter.actionable_keys(uid, rows)
    old_applied = frozenset(table.applied)
    fitter.seed_superseded(table, seed_from)
    steps = fitter.apply_records(table, uid, rows)
    if steps != len(expected_applied) or table.applied - old_applied != expected_applied:
        raise admission.Refused("candidate applied-key count differs from the preview")
    if not steps:
        # Match the existing fitter: a no-signal close must not retain rename seeding.
        table = fitter.parse_text_strict(parent_text)
    table.games[uid] = job.seq
    table.last_seq = job.seq
    candidate = fitter.write_text(table)
    if fitter.write_text(fitter.parse_text_strict(candidate)) != candidate:
        raise admission.Refused("candidate failed exact round-trip validation")
    return CandidateDraft(job, expected_parent_sha256, candidate.encode("utf-8"),
                          frozenset(expected_applied))
