"""M9.06 offline candidate custody. No CLI, fitter invocation or game caller.

The future controller must supply protected canonical paths, a verified fit
preview and admission, durable intent and the exclusive publication lock.
Only the reviewed manual promoter may call promote_reviewed. A matching
binding is an integrity check, not an authorization or a lock.
"""

import hashlib
import json
import os
import re
import stat
import tempfile
from dataclasses import dataclass
from pathlib import Path
from uuid import UUID

import fit_learn_all as fitter
from promote_learn_all import history_loss, knob_count
from validate_learn_all_receipt_v2 import Admission
from write_learn_all_receipt import RECEIPT


class Refused(ValueError):
    """The controller must hold this job and preserve its evidence."""


@dataclass(frozen=True)
class FitBinding:
    accepted: Path
    logs: Path
    admission: Admission
    accepted_sha256: str
    candidate_sha256: str
    receipt_sha256: str

    @property
    def candidate(self):
        return self.accepted.with_name(
            f"{self.accepted.stem}.candidate.{self.candidate_sha256}{self.accepted.suffix}"
        )

    @property
    def retired_snapshot(self):
        return self.accepted.with_name(
            f"{self.accepted.stem}.accepted.before.{self.accepted_sha256}{self.accepted.suffix}"
        )

    @property
    def active_receipt(self):
        return self.logs / RECEIPT

    @property
    def retired_receipt(self):
        return self.logs / f"learn_all_receipt.{self.admission.plan.game_uid}.{self.admission.seq}.json"


def _require(ok, reason):
    if not ok:
        raise Refused(reason)


def _sha(data):
    return hashlib.sha256(data).hexdigest()


def _verify(data, expected, label):
    _require(_sha(data) == expected, f"{label} SHA-256 mismatch")


def _read_optional(path):
    try:
        info = path.lstat()
    except FileNotFoundError:
        return None
    _require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1
             and not (getattr(info, "st_file_attributes", 0)
                      & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)),
             f"unsupported file identity: {path.name}")
    return path.read_bytes()


def _read_matching(path, expected, label):
    data = _read_optional(path)
    _require(data is not None, f"{label} is missing")
    _verify(data, expected, label)
    return data


def _stage(path, data):
    with tempfile.NamedTemporaryFile(dir=path.parent, prefix=".m906-", delete=False) as handle:
        staged = Path(handle.name)
        try:
            handle.write(data)
            handle.flush()
            os.fsync(handle.fileno())
        except BaseException:
            handle.close()
            staged.unlink(missing_ok=True)
            raise
    return staged


def _publish_once(path, data):
    existing = _read_optional(path)
    if existing is None:
        staged = _stage(path, data)
        try:
            # Same-volume no-clobber publication. Unsupported filesystems hold.
            try:
                os.link(staged, path)
            except FileExistsError:
                pass
        finally:
            staged.unlink()
        existing = _read_optional(path)
    _require(existing == data, f"conflicting or unreadable copy: {path.name}")
    return path


def _receipt(binding):
    _require(isinstance(binding, FitBinding) and isinstance(binding.admission, Admission),
             "missing fit binding")
    for value in (binding.accepted_sha256, binding.candidate_sha256, binding.receipt_sha256):
        _require(isinstance(value, str) and re.fullmatch(r"[a-f0-9]{64}", value),
                 "invalid expected SHA-256")
    _require(isinstance(binding.accepted, Path) and binding.accepted.is_absolute()
             and isinstance(binding.logs, Path) and binding.logs.is_absolute()
             and binding.accepted.name == "learn_all.yaml", "invalid publication paths")
    job = binding.admission
    uid = job.plan.game_uid
    try:
        game_id = UUID(uid)
    except (ValueError, TypeError, AttributeError) as exc:
        raise Refused("invalid admitted game UID") from exc
    _require(game_id.version == 4 and str(game_id) == uid
             and type(job.seq) is int and job.seq >= 0, "invalid admitted game or sequence")
    canonical = (json.dumps({"receipt": fitter.RECEIPT_KIND, "version": fitter.RECEIPT_VERSION,
                             "game_id": uid, "seq": job.seq}) + "\n").encode("utf-8")
    _require(job.receipt == canonical, "invalid admitted receipt bytes")
    _verify(canonical, binding.receipt_sha256, "admitted receipt")
    return canonical


def _table(data, label):
    try:
        return fitter.parse_text_strict(data.decode("utf-8"))
    except (UnicodeError, fitter.SnapshotError) as exc:
        raise Refused(f"invalid {label} snapshot") from exc


def _check_fit(binding, old_bytes, candidate_bytes):
    _verify(old_bytes, binding.accepted_sha256, "accepted snapshot")
    _verify(candidate_bytes, binding.candidate_sha256, "candidate snapshot")
    old = _table(old_bytes, "accepted")
    new = _table(candidate_bytes, "candidate")
    game_id = binding.admission.plan.game_uid
    seq = binding.admission.seq
    _require(game_id not in old.games and new.games.get(game_id) == seq and new.last_seq == seq,
             "candidate is not bound to the admitted game and sequence")
    _require(old.last_seq is None or seq > old.last_seq, "candidate sequence did not advance")
    loss = history_loss(old, new)
    _require(loss is None, f"candidate loses accepted history: {loss}")
    _require(old.champion == new.champion and old.feature_contract == new.feature_contract
             and new.champion != "A5", "candidate requires a separate council gate")
    old_weights = {(p, k): axes.mapw for p, knobs in old.personalities.items()
                   for k, axes in knobs.items() if axes.mapw}
    new_weights = {(p, k): axes.mapw for p, knobs in new.personalities.items()
                   for k, axes in knobs.items() if axes.mapw}
    _require(old_weights == new_weights, "candidate changes frozen map weights")
    return new


def publish_candidate(binding, fitted):
    """Publish exact reviewed fit bytes beside the accepted snapshot."""
    receipt = _receipt(binding)
    _require(_read_optional(binding.active_receipt) == receipt, "active receipt mismatch")
    old = _read_matching(binding.accepted, binding.accepted_sha256, "accepted snapshot")
    _require(type(fitted) is bytes, "missing fitted candidate bytes")
    _check_fit(binding, old, fitted)
    return _publish_once(binding.candidate, fitted)


def retire_receipt(binding):
    """Archive verified fit evidence, then remove only its matching active receipt."""
    receipt = _receipt(binding)
    old = _read_matching(binding.accepted, binding.accepted_sha256, "accepted snapshot")
    fitted = _read_matching(binding.candidate, binding.candidate_sha256, "candidate snapshot")
    _check_fit(binding, old, fitted)
    active = _read_optional(binding.active_receipt)
    if active is None:
        _require(_read_optional(binding.retired_receipt) == receipt, "receipt evidence missing or mismatched")
        return binding.retired_receipt
    _require(active == receipt, "active receipt mismatch")
    archive = _publish_once(binding.retired_receipt, receipt)
    _require(_read_optional(binding.active_receipt) == receipt, "active receipt changed before retirement")
    binding.active_receipt.unlink()
    return archive


def promote_reviewed(binding, *, approval):
    """Manual-only backend. Caller verifies external approval and holds the publication lock."""
    receipt = _receipt(binding)
    _require(isinstance(approval, FitBinding) and approval == binding, "manual approval mismatch")
    _require(_read_optional(binding.retired_receipt) == receipt, "retired receipt mismatch")
    _require(_read_optional(binding.active_receipt) is None, "active receipt still present")
    fitted = _read_matching(binding.candidate, binding.candidate_sha256, "candidate snapshot")
    current = _read_optional(binding.accepted)
    _require(current is not None, "accepted snapshot missing")
    if _sha(current) == binding.candidate_sha256:
        retired = _read_matching(binding.retired_snapshot, binding.accepted_sha256, "retired snapshot")
        new = _check_fit(binding, retired, fitted)
        _require(knob_count(new) > 0, "empty candidate cannot be promoted")
        return binding.retired_snapshot

    new = _check_fit(binding, current, fitted)
    _require(knob_count(new) > 0, "empty candidate cannot be promoted")
    retired_path = _publish_once(binding.retired_snapshot, current)
    staged = _stage(binding.accepted, fitted)
    try:
        _read_matching(binding.accepted, binding.accepted_sha256, "accepted snapshot")
        os.replace(staged, binding.accepted)
    finally:
        staged.unlink(missing_ok=True)
    _read_matching(binding.accepted, binding.candidate_sha256, "promoted snapshot")
    return retired_path
