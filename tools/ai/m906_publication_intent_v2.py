"""M9.06 offline controller fit intent and publication lock.

No runner calls this module. Provision one protected lock and journal per
publication domain before use. Their paths and file IDs are registered out
of band, and the same domain must cover every overlapping output.
"""

import hashlib
import json
import os
import re
import stat
from contextlib import contextmanager
from dataclasses import asdict, dataclass
from pathlib import Path
from uuid import UUID


class Hold(ValueError):
    """Stop the publication domain and preserve its evidence."""


class LockBusy(Hold):
    """Another owner holds the publication lock."""


@dataclass(frozen=True)
class Domain:
    root: Path
    lock_id: tuple
    journal_id: tuple


@dataclass(frozen=True)
class FitIntent:
    campaign: str
    slot: str
    job: str
    game_uid: str
    seq: int
    admission_sha256: str
    receipt_sha256: str
    working_parent_sha256: str
    candidate_sha256: str
    accepted_sha256: str
    fitter_sha256: str


@dataclass(frozen=True)
class IntentResult:
    appended: bool
    record_sha256: str
    head_sha256: str


_SHA = re.compile(r"[0-9a-f]{64}")
_NAME = re.compile(r"[A-Za-z0-9_.-]{1,128}")
_GENESIS = "0" * 64
_LOCK_MARKER = b"M9.06 publication lock v1\n"


def _require(ok, reason):
    if not ok:
        raise Hold(reason)


def _identity(info):
    return info.st_dev, info.st_ino


def _check_file(handle, path, expected):
    opened = os.fstat(handle.fileno())
    visible = path.lstat()
    _require(stat.S_ISREG(visible.st_mode) and visible.st_nlink == 1
             and not (getattr(visible, "st_file_attributes", 0)
                      & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0))
             and visible.st_ino and _identity(visible) == _identity(opened) == expected,
             f"unregistered or replaced {path.name}")


def _lock_byte(handle):
    if os.name == "nt":
        import msvcrt
        try:
            msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as exc:
            raise LockBusy("publication lock is busy or unavailable") from exc
    elif os.name == "posix":
        import fcntl
        try:
            fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as exc:
            raise LockBusy("publication lock is busy") from exc
    else:
        raise Hold("publication locking unsupported on this platform")


def _unlock_byte(handle):
    if os.name == "nt":
        import msvcrt

        handle.seek(0)
        msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)


def _intent_valid(intent):
    _require(isinstance(intent, FitIntent), "missing fit intent")
    _require(all(isinstance(value, str) and _NAME.fullmatch(value)
                 for value in (intent.campaign, intent.slot, intent.job)), "invalid intent identity")
    try:
        uid = UUID(intent.game_uid)
    except (ValueError, TypeError, AttributeError) as exc:
        raise Hold("invalid intent GameUid") from exc
    _require(uid.version == 4 and str(uid) == intent.game_uid
             and type(intent.seq) is int and intent.seq >= 0, "invalid intent GameUid or sequence")
    _require(all(isinstance(value, str) and _SHA.fullmatch(value)
                 for value in (intent.admission_sha256, intent.receipt_sha256,
                               intent.working_parent_sha256, intent.candidate_sha256,
                               intent.accepted_sha256, intent.fitter_sha256)), "invalid intent hash")


def _row(intent, previous):
    return (json.dumps({"version": 1, "previous": previous, "intent": asdict(intent)},
                       sort_keys=True, separators=(",", ":"), ensure_ascii=True) + "\n").encode("ascii")


def _hash(raw):
    return hashlib.sha256(raw).hexdigest()


def _add_unique(intent, records, slots, games, last_seq):
    slot = (intent.campaign, intent.slot)
    _require(intent.job not in records and slot not in slots
             and intent.game_uid not in games and intent.seq > last_seq,
             "conflicting job, slot, GameUid or sequence")
    slots.add(slot)
    games.add(intent.game_uid)


class _Publication:
    def __init__(self, domain, lock, journal):
        self._domain = domain
        self._lock = lock
        self._journal = journal

    def _check(self):
        domain = self._domain
        _require(not self._lock.closed and not self._journal.closed, "publication lock is closed")
        _check_file(self._lock, domain.root / "publication.lock", domain.lock_id)
        _check_file(self._journal, domain.root / "intent.jsonl", domain.journal_id)

    def record(self, intent):
        """Append or return the exact existing intent while the domain is locked."""
        self._check()
        _intent_valid(intent)
        self._journal.seek(0)
        head = _GENESIS
        records, slots, games = {}, set(), set()
        last_seq = -1
        for raw in self._journal:
            try:
                entry = json.loads(raw)
                previous = entry["previous"]
                item = FitIntent(**entry["intent"])
            except (ValueError, TypeError, KeyError, RecursionError, OverflowError) as exc:
                raise Hold("invalid or torn intent journal") from exc
            _intent_valid(item)
            _require(previous == head and raw == _row(item, head), "torn or divergent intent journal")
            _add_unique(item, records, slots, games, last_seq)
            last_seq = item.seq
            head = _hash(raw)
            records[item.job] = item, head

        self._check()
        previous = records.get(intent.job)
        if previous is not None:
            _require(previous[0] == intent, "job intent differs from the original")
            os.fsync(self._journal.fileno())
            return IntentResult(False, previous[1], head)

        _add_unique(intent, records, slots, games, last_seq)
        raw = _row(intent, head)
        offset = self._journal.tell()
        _require(self._journal.write(raw) == len(raw), "short intent write")
        self._journal.flush()
        os.fsync(self._journal.fileno())
        self._check()
        self._journal.seek(offset)
        _require(self._journal.read() == raw, "intent readback mismatch")
        digest = _hash(raw)
        return IntentResult(True, digest, digest)


@contextmanager
def publication_lock(domain):
    """Take a nonblocking OS lock on the stable, preprovisioned lock object."""
    _require(isinstance(domain, Domain) and isinstance(domain.root, Path)
             and domain.root.is_absolute() and domain.root.resolve(strict=True) == domain.root,
             "publication domain is not canonical")
    _require(domain.lock_id != domain.journal_id, "lock and journal must be distinct")
    lock_path = domain.root / "publication.lock"
    with lock_path.open("r+b", buffering=0) as lock:
        _check_file(lock, lock_path, domain.lock_id)
        _lock_byte(lock)
        try:
            _check_file(lock, lock_path, domain.lock_id)
            _require(lock.read(len(_LOCK_MARKER) + 1) == _LOCK_MARKER, "unrecognized publication lock")
            journal_path = domain.root / "intent.jsonl"
            with journal_path.open("r+b") as journal:
                _check_file(journal, journal_path, domain.journal_id)
                yield _Publication(domain, lock, journal)
        finally:
            _unlock_byte(lock)
