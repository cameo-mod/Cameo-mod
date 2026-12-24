"""M9.06 DEV admission for recorder v2. The game receipt remains v1.

Standalone successor to 6D4C26AB for f2cda9a10. Fable FC58C07A C1 requires
a reviewed build containing Terra 39699090 and the recorder bump. Pin only
such builds in Plan. The old producer can emit a spurious present zero.
The runner must attest naval_basis at load (completed graph vs unavailable).
Unknown provenance must stop before constructing Plan. No contract freeze,
R evidence, PR-6 accounting or runtime changes are made here.

Use only behind a reviewed runner. Plan comes from the approved launch, Terminal
from that attempt's independent close/drain evidence. Never derive them from
the JSONL being validated. The runner must verify authority, slot uniqueness,
build provenance, complete M9.05 joins and immutable input custody. For pending
recovery use the ORIGINAL plan and terminal evidence held by the job journal.
No CLI, latest-game fallback, fitter invocation or acceptance authority here.
"""

import hashlib
import json
import math
import re
from dataclasses import dataclass
from datetime import datetime, timezone
from typing import Optional, Tuple

import fit_learn_all as fitter
import learn_all_game_validity as judge

_GUID = re.compile(r"[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}")
_SHA = re.compile(r"[0-9a-f]{64}")
_NAME = re.compile(r"[A-Za-z0-9_.-]{1,128}")
_KNOB = re.compile(r"[a-z0-9_.]{1,96}")
_EPOCH = datetime(1970, 1, 1, tzinfo=timezone.utc)

# Proposed recorder-only bump. LearnAllExposure.cs:47-55 hashes the UTF-8
# prefix "cameo-map-features|v2|" plus IBotMapFeatures.cs:45-101 joined by "|".
# The same 57 ordered fields are assumed. Any schema change needs review.
_RECORDER_SHA256 = "3410ee970d56252b5a9ef99d61ae02e4adf4aae433b3b934dc968a191be5ff6f"
_WATER = 55  # water_share_permille (zero based). Seat-local fields may differ.


@dataclass(frozen=True)
class Plan:
    """Trusted launch and host load facts. Indices are zero-based world player indices."""
    game_uid: str
    load_seq: int
    bot_indices: Tuple[int, ...]
    build_sha256: str
    mod_version: str
    feature_version: int
    feature_sha256: str
    naval_basis: bool


@dataclass(frozen=True)
class Terminal:
    """Positive runner evidence, including producer counts before enqueue.

    A clean attempt excludes exceptions, diagnostics and discarded records.
    drained covers matches, exposure and proof. A successful no-producer
    result has no exposure file, no exposure indices and no exposure digest.
    """
    game_uid: str
    session_start: str
    build_sha256: str
    flavor: str
    regular_host: bool
    replay: bool
    loaded_save: bool
    status: str
    exit_code: int
    end_reason: str
    diagnostic: bool
    exception_count: int
    discarded_records: int
    drained: bool
    failed: int
    dropped: int
    matches_sha256: str
    exposure_indices: Tuple[int, ...]
    exposure_sha256: Optional[str]
    no_producers: bool


class Refused(ValueError):
    """Report the refusal and leave the job and every file untouched."""


def _require(ok, reason):
    if not ok:
        raise Refused(reason)


def _matches(pattern, text):
    return isinstance(text, str) and pattern.fullmatch(text) is not None


def _indices(values):
    _require(isinstance(values, tuple) and all(type(i) is int and i >= 0 for i in values),
             "invalid player indices")
    _require(len(values) == len(set(values)), "duplicate player index")
    return set(values)


def _check_attempt(plan, end):
    _require(isinstance(plan, Plan) and isinstance(end, Terminal), "missing launch or terminal evidence")
    _require(_matches(_GUID, plan.game_uid) and plan.game_uid == end.game_uid, "wrong or missing GameUid")
    _require(type(plan.load_seq) is int and plan.load_seq >= 0, "invalid load seq")
    _require(_matches(_SHA, plan.build_sha256) and plan.build_sha256 == end.build_sha256, "build drift")
    _require(isinstance(plan.mod_version, str) and plan.mod_version.strip(), "missing mod version")
    _require(type(plan.feature_version) is int and plan.feature_version == 2
             and plan.feature_sha256 == _RECORDER_SHA256, "expected recorder v2 pin required")
    _require(type(plan.naval_basis) is bool, "unknown naval basis")
    _require(end.flavor == "DEV" and end.regular_host is True and end.replay is False
             and end.loaded_save is False, "requires a regular DEV host game")
    _require(end.status == "ok" and type(end.exit_code) is int and end.exit_code == 0
             and end.end_reason == "natural", "unclean or interrupted game")
    _require(end.diagnostic is False and all(type(n) is int and n == 0
                                            for n in (end.exception_count, end.discarded_records)),
             "diagnostic, exception or discarded records")
    _require(end.drained is True and all(type(n) is int and n == 0 for n in (end.failed, end.dropped)),
             "incomplete terminal delivery")
    bots = _indices(plan.bot_indices)
    emitted = _indices(end.exposure_indices)
    _require(bots and emitted <= bots, "unexpected or empty bot roster")
    _require(end.no_producers is (not emitted), "ambiguous exposure delivery")


def _unique(pairs):
    result = {}
    for key, value in pairs:
        _require(key not in result, "duplicate JSON key")
        result[key] = value
    return result


def _number(text):
    value = float(text)
    _require(math.isfinite(value), "non-finite number")
    return value


def _rows(raw, digest, label):
    _require(type(raw) is bytes and raw.endswith(b"\n"), label + " missing, empty or torn")
    _require(hashlib.sha256(raw).hexdigest() == digest, label + " SHA-256 mismatch")
    rows = []
    for n, line in enumerate(raw[:-1].split(b"\n"), 1):
        try:
            row = json.loads(line.decode("utf-8"), object_pairs_hook=_unique,
                             parse_constant=_number, parse_float=_number)
        except (ValueError, RecursionError, OverflowError) as exc:
            raise Refused("%s line %d is invalid: %s" % (label, n, exc)) from exc
        _require(isinstance(row, dict), "%s line %d is not an object" % (label, n))
        rows.append(row)
    return rows


def _seats(entries):
    _require(isinstance(entries, list), "missing seat list")
    names = set()
    for entry in entries:
        _require(isinstance(entry, dict) and isinstance(entry.get("seat"), str), "bad seat")
        _require(entry["seat"] not in names, "repeated seat")
        names.add(entry["seat"])
    return names


def _check_matches(plan, end, rows):
    # This is the isolated per-attempt stream. Combining multiple runs (even
    # separable runs of the same UID) would make the four-field receipt ambiguous.
    expected = {"seat_%d" % (i + 1) for i in plan.bot_indices}
    _require(len(rows) == len(expected), "wrong match row count")
    _require(rows[0].get("recorded_utc") == end.session_start, "wrong session")
    previous = None
    players = []
    for row in rows:
        player = row.get("player")
        _require(isinstance(player, dict) and isinstance(player.get("seat"), str), "bad player")
        _require(isinstance(player.get("bot_type"), str) and player["bot_type"].strip()
                 and "takeover" not in row, "non-bot or takeover")
        players.append(player)
        seat = player["seat"]
        _require(row.get("game_uid") == plan.game_uid and row.get("record_id") == plan.game_uid + "|" + seat,
                 "wrong game or record ID")
        _require(type(row.get("schema")) is int and row.get("mod_version") == plan.mod_version,
                 "wrong schema type or mod version")
        _require(type(row.get("duration_ticks")) is int and row["duration_ticks"] > 0
                 and row["duration_ticks"] == rows[0]["duration_ticks"], "inconsistent game duration")
        try:
            when = judge.parse_utc(row.get("recorded_utc"))
        except (ValueError, OverflowError, judge.MatchesError) as exc:
            raise Refused("bad match timestamp") from exc
        _require((when - _EPOCH).total_seconds() >= plan.load_seq
                 and (previous is None or when >= previous), "invalid match chronology")
        previous = when
        _require(_seats(row.get("seats")) == expected, "wrong terminal seats")
        allies, opponents = _seats(row.get("allies")), _seats(row.get("opponents"))
        _require(not (allies & opponents) and (allies | opponents) == expected - {seat},
                 "inconsistent relationship roster")
    _require(_seats(players) == expected, "match roster differs from launch")
    verdict, reason = judge.judge_selected(judge.Game(end.session_start, rows, None))
    _require(verdict == judge.VALID, "%s: %s" % (verdict, reason))
    return int((previous - _EPOCH).total_seconds())


def _check_features(row, plan):
    # Only the game-level water column is compared across seats here.
    # Historical A-only rows stay on the forensic path.
    contract = row.get("feature_contract")
    _require(isinstance(contract, dict) and type(contract.get("version")) is int
             and contract == {"version": plan.feature_version, "sha256": plan.feature_sha256}, "feature contract drift")
    features = row.get("map_features")
    _require(isinstance(features, list) and len(features) == 57, "missing or incomplete v2 vector")
    for item in features:
        _require(isinstance(item, dict) and set(item) == {"present", "value"}
                 and type(item["present"]) is bool and type(item["value"]) is int
                 and -(2**31) <= item["value"] < 2**31 and (item["present"] or item["value"] == -1),
                 "invalid v2 feature")
    water = features[_WATER]
    _require(water["present"] is plan.naval_basis, "water presence disagrees with naval basis")
    if not water["present"]:
        return None  # canonical missing -1 checked above, never a measured zero
    _require(0 <= water["value"] <= 1000, "water share outside permille domain")
    return water["value"]


def _check_signals(row):
    # The DEV writer sanitizes before serialization. Corruption after that
    # point is a refusal, never another clamp or a silent no-signal close.
    knobs = row.get("knobs")
    _require(isinstance(knobs, list) and knobs, "missing knobs")
    for item in knobs:
        _require(isinstance(item, dict) and _matches(_KNOB, item.get("knob"))
                 and "__" not in item["knob"] and "signal" in item, "missing or invalid knob")
        signal = item["signal"]
        _require(signal is None or (type(signal) in (float, int) and -1 <= signal <= 1), "invalid signal")
        if "events" in item:
            events = item["events"]
            _require(isinstance(events, dict) and set(events) == {"up", "down"}
                     and all(type(n) is int and 0 <= n < 2**31 for n in events.values()), "invalid events")


def _check_exposures(plan, end, rows):
    _require(_seats(rows) == {"seat_%d" % i for i in end.exposure_indices}, "wrong exposure roster")
    water_values = set()
    for row in rows:
        _require(row.get("game_id") == plan.game_uid, "wrong exposure GameUid")
        for key in ("personality", "own_faction", "main_target", "main_target_style"):
            _require(key in row and (row[key] is None or _matches(_NAME, row[key])), "bad " + key)
        enemies = row.get("enemies")
        _require(isinstance(enemies, list), "missing enemies")
        for enemy in enemies:
            _require(isinstance(enemy, dict) and "weight" in enemy and "faction" in enemy
                     and (enemy["faction"] is None or _matches(_NAME, enemy["faction"])), "bad enemy")
        water_values.add(_check_features(row, plan))
        _check_signals(row)
    _require(len(water_values) == 1, "conflicting raw water share across seats")
    game_id, seq, error = fitter.check_records(rows)
    if error is not None:
        raise Refused(error[1])
    _require((game_id, seq) == (plan.game_uid, plan.load_seq), "wrong game or load seq")
    return seq


def prepare_receipt(plan, end, *, matches, exposure):
    """Return canonical v1 bytes. Only explicit no-producer evidence permits exposure=None."""
    _check_attempt(plan, end)
    end_seq = _check_matches(plan, end, _rows(matches, end.matches_sha256, "matches"))
    if end.no_producers:
        _require(exposure is None and end.exposure_sha256 is None, "unexpected exposure")
        seq = end_seq
    else:
        seq = _check_exposures(plan, end, _rows(exposure, end.exposure_sha256, "exposure"))
    receipt = {"receipt": fitter.RECEIPT_KIND, "version": fitter.RECEIPT_VERSION,
               "game_id": plan.game_uid, "seq": seq}
    return (json.dumps(receipt) + "\n").encode("utf-8")


def validate_pending(plan, end, *, matches, exposure, receipt):
    """Revalidate the original sealed inputs. Text-equivalent edits also fail."""
    expected = prepare_receipt(plan, end, matches=matches, exposure=exposure)
    _require(type(receipt) is bytes and receipt == expected, "pending receipt differs from sealed job")
    return expected

@dataclass(frozen=True)
class Admission:
    """Evidence identity for a job. Record it in completed history only after verified completion."""

    slot_id: str
    seq: int
    plan: Plan
    end: Terminal
    receipt: bytes


def classify_receipt(plan, end, *, matches, exposure, receipt, slot_id, attempt_number, completed):
    """Return a new Admission, or None for exact redelivery of a completed job.

    Slot and attempt come from the trusted launch ledger. Completed is the
    campaign's verified, ordered history. The caller must handle a pending
    job separately under its lock. This decision never reserves or fits.
    """
    _require(_matches(_NAME, slot_id), "invalid logical slot")
    _require(type(attempt_number) is int and attempt_number >= 1, "invalid attempt number")
    _require(attempt_number == 1, "restarted or retried logical slot")
    _require(isinstance(completed, tuple), "missing completed history")
    receipt = validate_pending(plan, end, matches=matches, exposure=exposure, receipt=receipt)
    candidate = Admission(slot_id, json.loads(receipt)["seq"], plan, end, receipt)

    slots = {}
    games = {}
    last_seq = -1
    for job in completed:
        _require(isinstance(job, Admission) and isinstance(job.plan, Plan)
                 and _matches(_NAME, job.slot_id) and _matches(_GUID, job.plan.game_uid)
                 and type(job.seq) is int and job.seq > last_seq
                 and job.slot_id not in slots and job.plan.game_uid not in games,
                 "conflicting completed history")
        slots[job.slot_id] = job
        games[job.plan.game_uid] = job
        last_seq = job.seq

    previous = games.get(plan.game_uid)
    if previous is not None:
        _require(previous == candidate, "duplicate game ID with a different slot or evidence")
        return None

    _require(slot_id not in slots, "restarted or retried logical slot")
    _require(candidate.seq > last_seq, "receipt sequence does not advance LastSeq")
    return candidate

