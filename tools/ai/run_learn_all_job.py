"""Manually submit one custody-verified DEV attempt into a private work domain.

No CLI or post-game callback. The named operator supplies its independently issued
approval pins and sealed launch/terminal facts. Use one canonical private root per
game, with learn_all.yaml provisioned from the approved working parent.
The USER ACK contains one manifest_sha256=<lowercase SHA-256> line for that game.
"""
import hashlib
import json
import os
import stat
from dataclasses import dataclass
from pathlib import Path

import fit_learn_all as fitter
import m905_game1_exposure as exposure_join
import m906_candidate_custody as custody
import m906_candidate_preview as preview
import m906_fit_approval as review
import m906_publication_intent_v2 as journal
import validate_learn_all_receipt_v2 as admission


@dataclass(frozen=True)
class ApprovedAttempt:
    campaign: str
    slot: str
    attempt: int
    ack_sha256: str
    manifest_sha256: str
    parent_sha256: str
    fitter_sha256: str
    terminal_key: tuple[str, int, str]
    matches_sha256: str
    exposure_sha256: str


@dataclass(frozen=True)
class Result:
    status: str
    reason: str = ""
    candidate_sha256: str = ""
    preview_sha256: str = ""


def _sha(data):
    return hashlib.sha256(data).hexdigest()


def _read_private(path):
    info = path.lstat()
    if (not stat.S_ISREG(info.st_mode) or info.st_nlink != 1
            or getattr(info, "st_file_attributes", 0) & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0)):
        raise admission.Refused(f"unregistered file: {path.name}")
    return path.read_bytes()


def _stage(handle, phase, **fields):
    line = (json.dumps({"phase": phase, **fields}, sort_keys=True) + "\n").encode("utf-8")
    handle.write(line)
    handle.flush()
    os.fsync(handle.fileno())


def submit(domain, authority, plan, end, *, user_ack, manifest):
    """Produce one private candidate and retire its existing receipt, or HOLD."""
    if (not isinstance(authority, ApprovedAttempt) or not isinstance(user_ack, bytes) or not user_ack
            or _sha(user_ack) != authority.ack_sha256 or not isinstance(manifest, bytes) or not manifest
            or _sha(manifest) != authority.manifest_sha256):
        return Result("HOLD", "missing or mismatched USER ACK or evidence manifest")
    binding_lines = [line for line in user_ack.splitlines() if line.startswith(b"manifest_sha256=")]
    if binding_lines != [b"manifest_sha256=" + authority.manifest_sha256.encode("ascii")]:
        return Result("HOLD", "USER ACK does not uniquely name the approved manifest SHA-256")
    if (not isinstance(plan, admission.Plan) or not isinstance(end, admission.Terminal)
            or (plan.game_uid, plan.load_seq, end.session_start) != authority.terminal_key
            or (end.matches_sha256, end.exposure_sha256) != (authority.matches_sha256, authority.exposure_sha256)):
        return Result("HOLD", "capture does not match the approved attempt")
    try:
        if not isinstance(domain, journal.Domain) or not isinstance(domain.root, Path):
            raise admission.Refused("registered private domain required")
        root = domain.root
        snapshot = root / "learn_all.yaml"
        accepted_parent = Path(fitter.DEFAULT_SNAPSHOT).parent
        if (fitter.same_path(snapshot, fitter.DEFAULT_SNAPSHOT)
                or any(fitter.same_path(path, accepted_parent) for path in (root, *root.parents))):
            raise admission.Refused("private domain is the accepted snapshot folder")
        with journal.publication_lock(domain) as locked:
            logs = root / "logs"
            if logs.resolve(strict=True) != logs:
                raise admission.Refused("logs must be a private canonical directory")
            parent = _read_private(snapshot)
            fitter_bytes = Path(fitter.__file__).read_bytes()
            if _sha(fitter_bytes) != authority.fitter_sha256:
                raise admission.Refused("fitter SHA-256 mismatch")
            match_path = logs / "cameo-ai-matches.jsonl"
            active = logs / "learn_all_receipt.json"
            stage_path = root / "stage.jsonl"
            # The strict validator must validate the UID before it is used in a pathname.
            if not isinstance(plan.game_uid, str) or admission._GUID.fullmatch(plan.game_uid) is None:
                raise admission.Refused("invalid host UID")
            exposure_path = logs / f"learn_all_exposure_{plan.game_uid}.jsonl"
            if end.no_producers:
                raise admission.Refused("no exposure produced for the candidate run")
            matches = _read_private(match_path)
            exposures = _read_private(exposure_path)
            rows = [json.loads(row) for row in exposures.split(b"\n") if row.strip()]
            identity = dict(campaign=authority.campaign, slot=authority.slot, attempt=authority.attempt,
                            uid=plan.game_uid, load_seq=plan.load_seq, session=end.session_start,
                            manifest_sha256=authority.manifest_sha256, ack_sha256=authority.ack_sha256)
            if os.path.lexists(stage_path):
                return _previous_result(stage_path, active, snapshot, logs, identity, matches, exposures,
                                        authority, plan, end, match_path, rows)
            receipt = _read_private(active)
            draft = preview.prepare_candidate(plan, end, matches=matches, exposure=exposures, receipt=receipt,
                                              working_parent=parent, expected_parent_sha256=authority.parent_sha256,
                                              slot_id=authority.slot, attempt_number=authority.attempt, completed=())
            joined, _ = exposure_join.join_game1(active, match_path, (plan.game_uid, plan.load_seq, end.session_start),
                                                 plan.bot_indices, rows, ())
            if (len(joined) != len(rows) or _read_private(active) != receipt
                    or _read_private(match_path) != matches or _read_private(exposure_path) != exposures):
                raise admission.Refused("joined capture changed during validation")

            job = draft.job
            binding = custody.FitBinding(snapshot, logs, job, draft.working_parent_sha256,
                                         _sha(draft.candidate), _sha(receipt))
            admitted = json.dumps({**identity, "matches_sha256": _sha(matches),
                                   "exposure_sha256": _sha(exposures),
                                   "receipt_sha256": binding.receipt_sha256}, sort_keys=True).encode("utf-8")
            intent = journal.FitIntent(
                campaign=authority.campaign, slot=authority.slot, job=plan.game_uid,
                game_uid=plan.game_uid, seq=job.seq, admission_sha256=_sha(admitted),
                receipt_sha256=binding.receipt_sha256, working_parent_sha256=draft.working_parent_sha256,
                candidate_sha256=binding.candidate_sha256, accepted_sha256=binding.accepted_sha256,
                fitter_sha256=authority.fitter_sha256,
            )
            with stage_path.open("xb") as stages:
                _stage(stages, "admitted", **identity, admission_sha256=_sha(admitted))
                recorded = locked.record(intent)
                if not recorded.appended:
                    raise admission.Refused("existing fit intent requires manual reconciliation")
                _stage(stages, "intent", sha256=recorded.record_sha256)
                verified = review.verify_fit_preview(
                    binding, intent, intent_sha256=recorded.record_sha256, admission_record=admitted,
                    working_parent=parent, candidate=draft.candidate, fitter_bytes=fitter_bytes,
                    evidence_manifest=manifest, expected_applied=draft.added_applied,
                )
                custody.publish_candidate(binding, draft.candidate)
                preview_sha256 = review.preview_sha256(verified)
                _stage(stages, "candidate", sha256=binding.candidate_sha256, preview_sha256=preview_sha256)
                custody.retire_receipt(binding)
                _stage(stages, "complete", **identity, candidate_sha256=binding.candidate_sha256,
                       preview_sha256=preview_sha256, receipt_sha256=binding.receipt_sha256,
                       matches_sha256=_sha(matches), exposure_sha256=_sha(exposures))
            return Result("CANDIDATE", candidate_sha256=binding.candidate_sha256, preview_sha256=preview_sha256)
    except (OSError, ValueError, TypeError, KeyError, fitter.SnapshotError) as exc:
        return Result("HOLD", str(exc))


def _previous_result(stage_path, active, snapshot, logs, identity, matches, exposures,
                     authority, plan, end, match_path, rows):
    raw = _read_private(stage_path)
    if not raw.endswith(b"\n") or os.path.lexists(active):
        return Result("HOLD", "interrupted or changed attempt requires manual reconciliation")
    history = [json.loads(line) for line in raw.splitlines()]
    if (not all(isinstance(row, dict) for row in history)
            or [row.get("phase") for row in history] != ["admitted", "intent", "candidate", "complete"]):
        return Result("HOLD", "incomplete stage history requires manual reconciliation")
    completed = history[-1]
    if (any(completed.get(key) != value for key, value in identity.items())
            or completed.get("matches_sha256") != _sha(matches)
            or completed.get("exposure_sha256") != _sha(exposures)
            or authority.attempt != 1 or _sha(_read_private(snapshot)) != authority.parent_sha256):
        return Result("HOLD", "completed attempt evidence changed")
    receipt = admission.prepare_receipt(plan, end, matches=matches, exposure=exposures)
    receipt_sha = _sha(receipt)
    candidate_sha = completed.get("candidate_sha256")
    preview_sha = completed.get("preview_sha256")
    if (not all(isinstance(value, str) and review._SHA.fullmatch(value) for value in (candidate_sha, preview_sha))
            or history[2].get("sha256") != candidate_sha or history[2].get("preview_sha256") != preview_sha):
        return Result("HOLD", "completed candidate stage does not match")
    archived = logs / f"learn_all_receipt.{plan.game_uid}.{plan.load_seq}.json"
    candidate = snapshot.with_name(f"learn_all.candidate.{candidate_sha}.yaml")
    if (receipt_sha != completed.get("receipt_sha256") or _read_private(archived) != receipt
            or _sha(_read_private(candidate)) != candidate_sha):
        return Result("HOLD", "completed candidate or receipt no longer matches")
    exposure_join.join_game1(archived, match_path, (plan.game_uid, plan.load_seq, end.session_start),
                             plan.bot_indices, rows, ())
    return Result("NO_OP", candidate_sha256=candidate_sha, preview_sha256=preview_sha)
