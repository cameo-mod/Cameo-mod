"""M9.06 static exact-fit preview and manual review artifact, without callers."""

import hashlib
import json
import re
from dataclasses import dataclass
from datetime import datetime

import fit_learn_all as fitter
from m906_candidate_custody import FitBinding
from m906_publication_intent_v2 import FitIntent
from promote_learn_all import history_loss


class Refused(ValueError):
    """The preview or manual review does not authorize proceeding."""


@dataclass(frozen=True)
class FitPreview:
    binding: FitBinding
    campaign: str
    controller_job: str
    intent_sha256: str
    working_parent_sha256: str
    fitter_sha256: str
    evidence_sha256: str
    added_applied: tuple


@dataclass(frozen=True)
class ManualApproval:
    preview_sha256: str
    reviewer_id: str
    approved_utc: str


_SHA = re.compile(r"[a-f0-9]{64}")
_REVIEWER = re.compile(r"[A-Za-z0-9_.@-]{1,128}")
_UTC = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z")


def _require(ok, reason):
    if not ok:
        raise Refused(reason)


def _sha(data):
    _require(type(data) is bytes, "exact bytes required")
    return hashlib.sha256(data).hexdigest()


def _is_sha(value):
    return isinstance(value, str) and _SHA.fullmatch(value) is not None


def _match(data, expected, label):
    _require(_is_sha(expected) and _sha(data) == expected, f"{label} SHA-256 mismatch")


def _canonical(payload):
    return (json.dumps(payload, sort_keys=True, separators=(",", ":"), ensure_ascii=True) + "\n").encode("ascii")


def _table(raw, label):
    try:
        return fitter.parse_text_strict(raw.decode("utf-8"))
    except (UnicodeError, fitter.SnapshotError) as exc:
        raise Refused(f"invalid {label} snapshot") from exc


def verify_fit_preview(binding, intent, *, intent_sha256, admission_record, working_parent,
                       candidate, fitter_bytes, evidence_manifest, expected_applied):
    """Check exact fit bytes and one game's accounting under the controller lock.

    The controller must resolve the record hash, the admission and the expected
    Applied keys from its protected intent and sealed inputs. This function
    neither runs the fitter nor checks the scorer's domain-specific claims.
    """
    _require(isinstance(binding, FitBinding) and isinstance(intent, FitIntent)
             and _is_sha(intent_sha256), "missing locked fit binding or intent")
    job = binding.admission
    uid = job.plan.game_uid
    _require((job.slot_id, uid, job.seq) == (intent.slot, intent.game_uid, intent.seq),
             "receipt and intent identities differ")
    _require(binding.accepted_sha256 == intent.accepted_sha256
             and binding.candidate_sha256 == intent.candidate_sha256
             and binding.receipt_sha256 == intent.receipt_sha256, "fit binding differs from intent")
    _match(admission_record, intent.admission_sha256, "admission record")
    _match(job.receipt, intent.receipt_sha256, "receipt")
    _match(working_parent, intent.working_parent_sha256, "working parent")
    _match(candidate, intent.candidate_sha256, "candidate")
    _match(fitter_bytes, intent.fitter_sha256, "fitter")

    _require(isinstance(expected_applied, frozenset)
             and all(isinstance(key, str) and key.startswith(uid + "|") for key in expected_applied),
             "invalid expected Applied scope")
    old = _table(working_parent, "working parent")
    new = _table(candidate, "candidate")
    _require(uid not in old.games and (old.last_seq is None or job.seq > old.last_seq),
             "receipt does not advance working history")
    _require(new.games == {**old.games, uid: job.seq} and new.last_seq == job.seq,
             "candidate must add exactly the admitted game")
    _require(new.applied == old.applied | expected_applied, "Applied delta mismatch")
    if not expected_applied:
        _require(fitter.stored_values(old) == fitter.stored_values(new),
                 "no-step fit changed stored values")
    loss = history_loss(old, new)
    _require(loss is None, f"candidate loses working history: {loss}")
    _require(isinstance(evidence_manifest, bytes) and evidence_manifest, "missing evidence manifest")

    return FitPreview(binding, intent.campaign, intent.job, intent_sha256, intent.working_parent_sha256,
                      intent.fitter_sha256, _sha(evidence_manifest), tuple(sorted(expected_applied)))


def preview_sha256(preview):
    binding = preview.binding
    job = binding.admission
    return _sha(_canonical({
        "kind": "m906_fit_preview",
        "version": 1,
        "campaign": preview.campaign,
        "job": preview.controller_job,
        "slot": job.slot_id,
        "game_uid": job.plan.game_uid,
        "seq": job.seq,
        "accepted_path": str(binding.accepted),
        "logs_path": str(binding.logs),
        "accepted_sha256": binding.accepted_sha256,
        "candidate_sha256": binding.candidate_sha256,
        "receipt_sha256": binding.receipt_sha256,
        "intent_sha256": preview.intent_sha256,
        "working_parent_sha256": preview.working_parent_sha256,
        "fitter_sha256": preview.fitter_sha256,
        "evidence_sha256": preview.evidence_sha256,
        "added_applied": preview.added_applied,
    }))


def approval_bytes(approval):
    """Serialize a human decision artifact. Serialization confers no authority."""
    _require(isinstance(approval, ManualApproval) and _is_sha(approval.preview_sha256)
             and isinstance(approval.reviewer_id, str) and _REVIEWER.fullmatch(approval.reviewer_id)
             and isinstance(approval.approved_utc, str) and _UTC.fullmatch(approval.approved_utc),
             "invalid manual approval")
    try:
        datetime.fromisoformat(approval.approved_utc[:-1] + "+00:00")
    except ValueError as exc:
        raise Refused("invalid approval timestamp") from exc
    return _canonical({"kind": "m906_manual_promotion", "version": 1,
                       "preview_sha256": approval.preview_sha256,
                       "reviewer_id": approval.reviewer_id, "approved_utc": approval.approved_utc})


def reviewed_binding(preview, artifact, *, approved_sha256, reviewer_id):
    """Return the exact binding the future manual promoter can pass to promote_reviewed.

    The approved digest and reviewer must come from an independently trusted,
    separately authorized controller record. Never derive them from artifact.
    """
    _match(artifact, approved_sha256, "manual approval")
    try:
        raw = json.loads(artifact)
        approval = ManualApproval(raw["preview_sha256"], raw["reviewer_id"], raw["approved_utc"])
    except (ValueError, KeyError, TypeError, RecursionError, OverflowError) as exc:
        raise Refused("invalid manual approval") from exc
    _require(artifact == approval_bytes(approval), "noncanonical manual approval")
    _require(approval.reviewer_id == reviewer_id and approval.preview_sha256 == preview_sha256(preview),
             "manual approval reviewer or preview mismatch")
    return preview.binding
