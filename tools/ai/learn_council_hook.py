"""LEARN_COUNCIL_HOOK_01: the council in fit_learn_all, a shadow of A, DEV only.

Plan pending/LEARN_COUNCIL_HOOK_01_PLAN_02.md (a9b0d02e), Fable GO TO BUILD (43cc4b65). The commit order and the stamp file are by
Fable's GO in pending/R_LEARN_COUNCIL_R3_F1_2044EA62_AND_HOOK_ORDER_FABLE_01.md (1f6b1f29, O1-O5). Orchestrator rulings Q1-Q4 (12-19):
- Q1: exit 0 plus a log line when the council fails and A stepped;
- Q2: an illegal file set is refused and A still steps;
- Q3: a pinned contract file, d = 0 to start;
- Q4: armed once the council tests pass on the Leader's slot word.

Governing rule (Fable): with the council on, A's step and A's snapshot write are the same code and the same bytes as today in every
case. Nothing the council does can write, replace or delay the snapshot.

fit_learn_all.main calls this module at four points, and only with --council:
- capture: right after apply_records, a read-only render of A's table;
- replay: a closed game;
- finish: after the dry-run print;
- finish: after A's successful os.replace of the snapshot.
Everything the council does runs after A's write, under the same lock (O3). finish never raises an Exception, so A's exit code and
the lock release are as today. A KeyboardInterrupt still stops the fitter (Fable N5: Exception, never BaseException).

finish, in order:
1. Recovery of an interrupted council commit (the journal; never under --dry-run, Fable N2).
2. The clone. It is parsed from the bytes A parsed, never re-read (O1). The legal set is read against that pre-game table (below).
3. load_council with the pinned contract. Missing files mean first use; a refused file gives REFUSED 5, a damaged file REFUSED 6.
4. On a gap: learn_council_resp.gap_restart (Fable C3; open slope points close, Z restarts as at first use).
5. seed_superseded on the clone, then per knob in sorted order apply_game_bc(..., step=apply_game_r(...)). That is one A step per
   knob on the clone, which is then discarded.
   Predictions are captured before this step and committed as one shadow batch alongside the generation.
6. The check. The clone's text must equal A's captured post-step text, else COUNCIL_ERROR CloneMismatch and no write. The three
   side texts must re-parse to themselves.
7. The commit of one generation: the three side files, stamp and the append-only shadow batch.
   - Write <file>.next and fsync each.
   - Write learn_council_commit.json under a temp name, fsync it and rename it. The rename is the commit point (Fable H1).
   - os.replace each file in GENERATION order, finish the verified shadow append, then delete the journal.

Legal sets (after recovery; REPLAY is decided first, by fit_learn_all, Fable N3):
| folder | condition | outcome |
|---|---|---|
| no generation file or shadow log | (any) | FIRST_USE: the council starts at this game and reports earlier games |
| all four, hashes match the stamp | the pre-game snapshot holds the stamp (game, seq), no later game | OK |
| all four, hashes match the stamp | the snapshot holds the stamp, n later games (see below) | GAP n: legal (Fable F1) |
| some missing | (any) | REFUSED 6 lost_file |
| all four | a hash differs from the stamp, or the stamp is damaged | REFUSED 6 |
| all four | the snapshot does not hold the stamp | REFUSED 6 stamp_not_in_snapshot (only an operator-restored snapshot can do this, O4) |

The n later games of a GAP are runs without --council, or a crash or OSError between A's write and the council commit. In both cases
the council has the effect Fable's C1 asked for: its files equal a council that never saw those games.

Repair of a REFUSED 6 (Fable N4): restore the council folder from the backup that matches the snapshot. Without one, move the folder
aside under a successor name, logged; the next run is a logged FIRST_USE. A refusal never blocks A (Q2).

Log grammar (fit log, one line per council outcome; council_counts parses it, for post_game_learn_all and the prelaunch check):
COUNCIL_OK, COUNCIL_FIRST_USE, COUNCIL_GAP, COUNCIL_REPLAY, COUNCIL_REFUSED exit=<5|6>, COUNCIL_ERROR <type>. A dry run writes no file:
its one COUNCIL_DRY line goes to stderr.
"""
import hashlib
import json
import os
import re
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import fit_learn_all as fla  # noqa: E402
import learn_council_resp as lcr  # noqa: E402
import learn_council_r as lr  # noqa: E402
import learn_council_bc as bc  # noqa: E402
import learn_council_load as lcl  # noqa: E402

FOLDER_SUFFIX = ".council"
STAMP_FILE = "learn_council_stamp.json"
JOURNAL_FILE = "learn_council_commit.json"
NEXT_SUFFIX = ".next"
TMP_SUFFIX = ".tmp"  # the journal before its commit-point rename (Fable H1)
STAMP_VERSION = 1
SHADOW_STAMP_VERSION = 2
JOURNAL_VERSION = 1
SHADOW_JOURNAL_VERSION = 2
SHADOW_FILE = "learn_council_shadow.jsonl"
SHADOW_WEIGHTS = (334, 333, 333)
SIDE_FILES = (lcl.STATE_FILE, lcl.R_STATE_FILE, lcl.BC_STATE_FILE)
GENERATION = SIDE_FILES + (STAMP_FILE,)  # one council generation: the three side files and their stamp, committed together
CONTRACT_FILE = os.path.join(HERE, "learn_council_contract_01.json")  # pinned (Q3): a new contract gets a successor file name
REFUSED = lcl.REFUSE_EXIT_CODE
DAMAGED = lcl.DAMAGED_EXIT_CODE
MAX_READ_ROWS = 100000  # the read-proof rows of one game (16 seats x every knob); a bigger file is a writer bug
SHA_HEX = re.compile(r"^[0-9a-f]{64}\Z")
LOG_LINE = re.compile(r"^[^\t]*\t(?P<game>[^\t]*)\tCOUNCIL_(?P<kind>[A-Z_]+)(?: |$)")
SUMMARY = (("OK", "ok"), ("FIRST_USE", "first"), ("GAP", "gap"), ("REPLAY", "replay"), ("REFUSED", "refused"), ("ERROR", "error"))


class CouncilRefused(Exception):
    """An illegal council folder: exit_code 5 (refused) or 6 (damaged). The folder is left as it is; A steps (Q2)."""

    def __init__(self, exit_code, reason):
        Exception.__init__(self, reason)
        self.exit_code = exit_code


class CloneMismatch(Exception):
    """The clone's step did not give A's bytes: the council writes nothing (plan 02 section 3 step 7)."""


def folder_for(snapshot_path):
    """The council folder of one snapshot: <snapshot dir>/<snapshot file name>.council, derived and never passed in (C3)."""
    path = os.path.abspath(snapshot_path)
    return os.path.join(os.path.dirname(path), os.path.basename(path) + FOLDER_SUFFIX)


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def _read(path):
    """The file's bytes, or None when it does not exist."""
    try:
        with open(path, "rb") as handle:
            return handle.read()
    except FileNotFoundError:
        return None


def _canonical(obj):
    return json.dumps(obj, sort_keys=True, separators=(",", ":")) + "\n"


def _write_synced(path, data):
    with open(path, "wb") as handle:
        handle.write(data)
        handle.flush()
        os.fsync(handle.fileno())


def _game_ok(game_id, seq):
    return (isinstance(game_id, str) and fla.GAME_ID.match(game_id) is not None and isinstance(seq, int)
            and not isinstance(seq, bool) and seq >= 0)


# ---------------------------------------------------------------- stamp and journal

def stamp_text(game_id, seq, hashes, shadow_bytes=None):
    """Pin the three side files and the committed shadow length for one generation."""
    obj = {"files": dict(hashes), "game_id": game_id, "seq": seq, "version": STAMP_VERSION}
    if shadow_bytes is not None:
        obj.update(version=SHADOW_STAMP_VERSION, shadow_bytes=shadow_bytes)
    return _canonical(obj)


def shadow_size(folder):
    try:
        return os.path.getsize(os.path.join(folder, SHADOW_FILE))
    except FileNotFoundError:
        return 0


def parse_stamp(data):
    """Return game, seq, side file hashes and shadow length. A legacy stamp has length zero."""
    try:
        obj = json.loads(data.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        raise CouncilRefused(DAMAGED, "stamp_damaged: %s is not JSON" % STAMP_FILE)
    fields = {"files", "game_id", "seq", "version"}
    if not isinstance(obj, dict) or not fields <= obj.keys():
        raise CouncilRefused(DAMAGED, "stamp_damaged: missing required entries")
    if type(obj["version"]) is not int or obj["version"] not in (STAMP_VERSION, SHADOW_STAMP_VERSION):
        raise CouncilRefused(REFUSED, "stamp version %r is unsupported" % obj["version"])
    size = 0
    if obj["version"] == SHADOW_STAMP_VERSION:
        fields.add("shadow_bytes")
        size = obj.get("shadow_bytes")
    if set(obj) != fields or type(size) is not int or size < 0:
        raise CouncilRefused(DAMAGED, "stamp_damaged: invalid entries or shadow length")
    files = obj["files"]
    if (not _game_ok(obj["game_id"], obj["seq"]) or not isinstance(files, dict) or set(files) != set(SIDE_FILES)
            or not all(isinstance(h, str) and SHA_HEX.match(h) for h in files.values())):
        raise CouncilRefused(DAMAGED, "stamp_damaged: bad game, seq or file hashes")
    if _canonical(obj).encode("utf-8") != data:
        raise CouncilRefused(DAMAGED, "stamp_damaged: not in the canonical form")
    return obj["game_id"], obj["seq"], files, size


def journal_text(game_id, seq, hashes, shadow=None):
    """The generation's file hashes and optional verified append at a fixed offset."""
    obj = {"files": [[n, h] for n, h in hashes], "game_id": game_id, "seq": seq, "version": JOURNAL_VERSION}
    if shadow is not None:
        obj.update(version=SHADOW_JOURNAL_VERSION, shadow=shadow)
    return _canonical(obj)


def parse_journal(data):
    """Read either the original journal or one carrying a shadow append."""
    try:
        obj = json.loads(data.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        raise CouncilRefused(DAMAGED, "journal_damaged: not JSON")
    fields = {"files", "game_id", "seq", "version"}
    if not isinstance(obj, dict):
        raise CouncilRefused(DAMAGED, "journal_damaged: expected a mapping")
    version = obj.get("version")
    if type(version) is not int or version not in (JOURNAL_VERSION, SHADOW_JOURNAL_VERSION):
        raise CouncilRefused(DAMAGED, "journal_damaged: bad version")
    if version == SHADOW_JOURNAL_VERSION:
        fields.add("shadow")
    if set(obj) != fields:
        raise CouncilRefused(DAMAGED, "journal_damaged: bad entries")
    files = obj["files"]
    if (not _game_ok(obj["game_id"], obj["seq"]) or not isinstance(files, list) or len(files) != len(GENERATION)
            or [f[0] if isinstance(f, list) and len(f) == 2 else None for f in files] != list(GENERATION)
            or not all(isinstance(f[1], str) and SHA_HEX.match(f[1]) for f in files)):
        raise CouncilRefused(DAMAGED, "journal_damaged: the files are not the generation with sha256 hashes")
    shadow = obj.get("shadow")
    if version == SHADOW_JOURNAL_VERSION and (
            not isinstance(shadow, dict) or set(shadow) != {"offset", "text"}
            or type(shadow["offset"]) is not int or shadow["offset"] < 0
            or not isinstance(shadow["text"], str) or not shadow["text"].endswith("\n")):
        raise CouncilRefused(DAMAGED, "journal_damaged: bad shadow append")
    return obj["game_id"], obj["seq"], [(n, h) for n, h in files], shadow


def _shadow_progress(path, offset, batch):
    """Verify the append boundary and any already-written prefix under the fitter lock."""
    try:
        with open(path, "rb") as handle:
            if offset:
                handle.seek(offset - 1)
                if handle.read(1) != b"\n":
                    raise CouncilRefused(DAMAGED, "journal_damaged: invalid shadow offset")
            prefix = handle.read(len(batch) + 1)
    except FileNotFoundError:
        if offset:
            raise CouncilRefused(DAMAGED, "journal_damaged: missing shadow prefix")
        return 0
    if not batch.startswith(prefix):
        raise CouncilRefused(DAMAGED, "journal_damaged: shadow tail differs from journal")
    return len(prefix)


def recover(folder, dry_run=False):
    """Complete or clear an interrupted council commit. Touches the council folder only, never the snapshot.

    Returns (note or None, pending). pending is True only under dry_run when a journal waits: a dry run writes nothing (Fable N2).
    - A journal: each listed file whose .next carries the listed hash is replaced from it; a file that already carries the listed
      hash is done. Then the journal is deleted.
    - CouncilRefused 6 journal_damaged, nothing touched: a .next whose hash differs from the journal, or a listed file that is
      neither done nor pending.
    - .next files or a journal temp without a journal: a crash before the commit point. They are deleted."""
    journal_path = os.path.join(folder, JOURNAL_FILE)
    journal = _read(journal_path)
    if journal is None:
        # a crash before the commit point: .next files and a journal temp (written, never renamed) are stale
        stale = [n + NEXT_SUFFIX for n in GENERATION if os.path.exists(os.path.join(folder, n + NEXT_SUFFIX))]
        if os.path.exists(os.path.join(folder, JOURNAL_FILE + TMP_SUFFIX)):
            stale.append(JOURNAL_FILE + TMP_SUFFIX)
        if not stale:
            return None, False
        if dry_run:
            return "stale_next=%d (dry run: left)" % len(stale), False
        for name in stale:
            os.remove(os.path.join(folder, name))
        return "stale_next_removed=%d" % len(stale), False
    game_id, seq, listed, shadow = parse_journal(journal)
    shadow_path = os.path.join(folder, SHADOW_FILE)
    if shadow is not None:
        batch = shadow["text"].encode("utf-8")
        shadow_done = _shadow_progress(shadow_path, shadow["offset"], batch)
    pending = []
    for name, sha in listed:
        nxt = _read(os.path.join(folder, name + NEXT_SUFFIX))
        if nxt is not None:
            if sha256_bytes(nxt) != sha:
                raise CouncilRefused(DAMAGED, "journal_damaged: %s%s does not carry the listed hash" % (name, NEXT_SUFFIX))
            pending.append(name)
            continue
        current = _read(os.path.join(folder, name))
        if current is None or sha256_bytes(current) != sha:
            raise CouncilRefused(DAMAGED, "journal_damaged: %s is neither done nor pending" % name)
    if dry_run:
        return "pending_journal game=%s seq=%d (dry run: not replayed)" % (game_id, seq), True
    for name in pending:
        os.replace(os.path.join(folder, name + NEXT_SUFFIX), os.path.join(folder, name))
    if shadow is not None:
        with open(shadow_path, "ab") as handle:
            handle.write(batch[shadow_done:])
            handle.flush()
            os.fsync(handle.fileno())
    os.remove(journal_path)
    return "recovered game=%s seq=%d files=%d" % (game_id, seq, len(pending)), False


def commit(folder, game_id, seq, texts):
    """Write one generation (texts = {name: text} over GENERATION) through the journal. OSError propagates (COUNCIL_ERROR)."""
    os.makedirs(folder, exist_ok=True)
    blobs = [(n, texts[n].encode("utf-8")) for n in GENERATION]
    for name, data in blobs:
        _write_synced(os.path.join(folder, name + NEXT_SUFFIX), data)
    shadow = None
    if texts.get(SHADOW_FILE):
        shadow = {"offset": shadow_size(folder), "text": texts[SHADOW_FILE]}
    journal = journal_text(game_id, seq, [(n, sha256_bytes(d)) for n, d in blobs], shadow)
    # Fable H1 (36e48477): never written in place, so a torn write is never a journal; the os.replace is the commit point
    _write_synced(os.path.join(folder, JOURNAL_FILE + TMP_SUFFIX), journal.encode("utf-8"))
    os.replace(os.path.join(folder, JOURNAL_FILE + TMP_SUFFIX), os.path.join(folder, JOURNAL_FILE))
    recover(folder)


def legal_set(folder, pre):
    """(mode, stamp or None, gap) for the folder after recovery, against the pre-game table pre (the snapshot A parsed).
    mode "FIRST_USE" | "OK" | "GAP"; CouncilRefused otherwise (the table in the module text)."""
    present = [n for n in GENERATION if os.path.exists(os.path.join(folder, n))]
    if not present:
        if shadow_size(folder):
            raise CouncilRefused(DAMAGED, "lost_file: shadow log exists without its generation")
        return "FIRST_USE", None, len(pre.games)
    if len(present) != len(GENERATION):
        missing = [n for n in GENERATION if n not in present]
        raise CouncilRefused(DAMAGED, "lost_file: %s missing" % ", ".join(missing))
    game_id, seq, files, size = parse_stamp(_read(os.path.join(folder, STAMP_FILE)))
    if shadow_size(folder) != size:
        raise CouncilRefused(DAMAGED, "shadow_length_mismatch: restore the log with its generation")
    for name in SIDE_FILES:
        if sha256_bytes(_read(os.path.join(folder, name))) != files[name]:
            raise CouncilRefused(DAMAGED, "hash_mismatch: %s is not the file its stamp lists" % name)
    if pre.games.get(game_id) != seq:
        raise CouncilRefused(DAMAGED, "stamp_not_in_snapshot: the council closed game %s seq %d, the snapshot does not hold it "
                                      "(an operator-restored snapshot; restore the matching council backup)" % (game_id, seq))
    gap = sum(1 for s in pre.games.values() if s > seq)
    return ("GAP" if gap else "OK"), (game_id, seq), gap


# ---------------------------------------------------------------- inputs

def load_contract(path=CONTRACT_FILE):
    """(contract tuple, contract_hash or None, trend) from the pinned contract file. ValueError when it is not one."""
    with open(path, "r", encoding="utf-8") as handle:
        obj = json.loads(handle.read())
    if not isinstance(obj, dict) or set(obj) != {"features", "feature_contract", "name", "trend", "version"}:
        raise ValueError("%s: the entries are not features, feature_contract, name, trend, version" % path)
    if not isinstance(obj["trend"], bool) or not isinstance(obj["features"], list):
        raise ValueError("%s: trend is a bool and features a list" % path)
    contract = []
    for entry in obj["features"]:
        if not isinstance(entry, dict) or set(entry) != {"name", "c", "s", "index"}:
            raise ValueError("%s: a feature is {name, c, s, index}" % path)
        contract.append((entry["name"], entry["c"], entry["s"], entry["index"]))
    identity = obj["feature_contract"]
    if identity is not None and lcr.contract_identity(identity) is None:
        raise ValueError("%s: feature_contract is null or {version, sha256}" % path)
    return tuple(contract), identity, obj["trend"]


def read_proof_rows(path):
    """The S0 end-phase read rows of one game (JSONL), or [] without a file argument (A-only seats). A given file that is missing or
    malformed raises (COUNCIL_ERROR): a writer failure is never read as 'no proof'."""
    if path is None:
        return []
    rows = []
    with open(path, "r", encoding="utf-8") as handle:
        for line in handle:
            line = line.strip()
            if not line:
                continue
            if len(rows) >= MAX_READ_ROWS:
                raise ValueError("%s holds more than %d read rows" % (path, MAX_READ_ROWS))
            rows.append(json.loads(line))
    return rows


def _one_line(exc):
    return " ".join(str(exc).split())[:400]


def shadow_text(bcstate, cstate, game_id, seq, seats_by_knob, mode, gap):
    """One pre-update observation per knob and seat; missing read proof is explicit."""
    lines = []
    for knob, seats in sorted(seats_by_knob.items()):
        response = lcr.evaluate(cstate, knob)
        kappa = response["kappa_used"] if response["measured"] else None
        for seat in sorted(seats, key=lambda row: str(row.seat_id)):
            table = seat.personality or bc.ANY
            ctx = bc.context_of(bcstate, seat)
            if ctx is None:
                b = c = {"value": None, "reasons": ["unknown_context"]}
            else:
                b = bc.evaluate_b(bcstate, knob, table, ctx, kappa)
                c = bc.evaluate_c(bcstate, knob, table, ctx, kappa)
            a = seat.value if seat.read is True else None
            if type(a) is not int or not fla.STORE_MIN <= a <= fla.STORE_MAX:
                a = None
            blend = None if a is None else bc.shadow_blend(
                a, SHADOW_WEIGHTS, bc.PERMILLE, lambda: b["value"], lambda: c["value"])
            lines.append(_canonical({
                "version": 1, "game_id": game_id, "seq": seq, "seat": seat.seat_id, "knob": knob,
                "table": table, "context": None if ctx is None else ctx.key(),
                "a": a, "a_reason": "no_read_value" if a is None else None,
                "a_value_changed": seat.value_changed, "a_clamp_hit": seat.clamp_hit,
                "b": b["value"], "b_reasons": b["reasons"], "c": c["value"], "c_reasons": c["reasons"],
                "kappa": kappa, "kappa_measured": response["measured"], "kappa_reason": response["reason"],
                "fixed_shadow_weights": SHADOW_WEIGHTS, "shadow_blend": blend, "authority": 0,
                "generation_mode": mode, "earlier_games_missing_from_council": gap,
            }))
    return "".join(lines)


# ---------------------------------------------------------------- the hook

class CouncilHook:
    """The council for one fit_learn_all run (constructed only with --council). log = the fitter's fit-log writer."""

    def __init__(self, snapshot_path, log, read_proof=None, dry_run=False, contract_path=CONTRACT_FILE, err=None, batch=None):
        self.folder = folder_for(snapshot_path)
        self.log = log
        self.read_proof = read_proof
        self.dry_run = dry_run
        self.contract_path = contract_path
        self.err = err
        self.a_text = None
        self.capture_error = None
        self.batch = batch
        self.line = None  # the last outcome line (tests)

    def capture(self, table):
        """O2: A's table right after apply_records, rendered read-only. A failure is kept for finish (COUNCIL_ERROR), A goes on."""
        try:
            self.a_text = fla.write_text(table)
        except Exception as exc:  # noqa: BLE001 - O2: never A's failure
            self.capture_error = exc

    def replay(self):
        """A closed game: no council work, no write (Fable N3: REPLAY is decided first)."""
        self._emit("COUNCIL_REPLAY")

    def finish(self, old_text, game_id, seq, records, seed_from, shadow_records, origin_text=None):
        """The council's whole run for this game (module text). Never raises an Exception (O3)."""
        try:
            line = self._run(old_text, game_id, seq, records, seed_from, shadow_records, origin_text)
        except CouncilRefused as exc:
            line = "COUNCIL_REFUSED exit=%d %s" % (exc.exit_code, _one_line(exc))
        except lcl.CouncilLoadError as exc:
            line = "COUNCIL_REFUSED exit=%d %s" % (exc.exit_code, _one_line(exc))
        except Exception as exc:  # noqa: BLE001 - Q1 (a): the council never changes A's outcome
            line = "COUNCIL_ERROR %s %s" % (type(exc).__name__, _one_line(exc))
        self._emit(line)

    def _emit(self, line):
        self.line = line
        err = self.err if self.err is not None else sys.stderr
        if self.dry_run:
            try:
                err.write(line + "\n")
            except Exception:  # noqa: BLE001
                pass
            return
        try:
            self.log(line)
        except Exception as exc:  # noqa: BLE001 - a fit log that cannot be written is reported, never A's failure
            try:
                err.write("%s (fit log not written: %s)\n" % (line, _one_line(exc)))
            except Exception:  # noqa: BLE001
                pass

    def _run(self, old_text, game_id, seq, records, seed_from, shadow_records, origin_text=None):
        started = time.perf_counter()
        note, pending = recover(self.folder, self.dry_run)
        if pending:
            return "COUNCIL_DRY %s" % note
        if self.capture_error is not None:
            raise RuntimeError("the capture of A's post-step text failed: %r" % (self.capture_error,))
        if self.a_text is None:
            raise RuntimeError("A's post-step text was not captured")
        clone = fla.parse_text_strict(old_text) if old_text is not None else fla.Table()  # O1: the bytes A parsed
        mode, _stamp, gap = legal_set(self.folder, clone)
        contract, identity, trend = load_contract(self.contract_path)
        state_path, r_path, bc_path = lcl.side_file_paths(self.folder)
        cstate, rstate, bcstate = lcl.load_council(state_path, r_path, bc_path, contract, identity, trend)
        if gap and cstate.batch is not None:
            if self.batch is not None and self.batch[0] == cstate.batch.id:
                raise CouncilRefused(REFUSED, "an earlier merge in this council batch is missing")
            cstate.close_batch(commit=False)
        closed = lcr.gap_restart(cstate) if gap else 0
        snapshot_games = len(clone.games)
        fla.seed_superseded(clone, seed_from)
        baseline = None
        actual_origin = None
        if self.batch is not None and self.batch[2] > 1 and (cstate.batch is None or cstate.batch.id != self.batch[0]):
            baseline = fla.write_text(clone)
            if origin_text is not None:
                actual_origin = sha256_bytes(origin_text.encode("utf-8"))
        try:
            cstate.before_game(self.batch, seq, baseline, actual_origin)
        except lcr.StateRefused as exc:
            raise CouncilRefused(REFUSED, _one_line(exc)) from exc

        proof = read_proof_rows(self.read_proof)
        shadow_seats = lcr.join_records(shadow_records, proof)
        shadow = shadow_text(bcstate, cstate, game_id, seq, shadow_seats, mode, gap)
        seats = lcr.join_records(records, proof)
        for knob in sorted(seats):
            group = seats[knob]
            bc.apply_game_bc(bcstate, cstate, clone, game_id, knob, group, seq=seq,
                             step=lambda k=knob, s=group: lr.apply_game_r(rstate, cstate, clone, game_id, k, s, seq=seq))
        if fla.write_text(clone) != self.a_text:
            raise CloneMismatch("clone_mismatch: the council's A step on the clone differs from A's step; nothing written")
        cstate.after_game()
        texts = {lcl.STATE_FILE: lcr.state_to_text(cstate), lcl.R_STATE_FILE: lr.r_state_to_text(rstate),
                 lcl.BC_STATE_FILE: bc.bc_state_to_text(bcstate)}
        if (lcr.state_to_text(lcr.state_from_text(texts[lcl.STATE_FILE])) != texts[lcl.STATE_FILE]
                or lr.r_state_to_text(lr.r_state_from_text(texts[lcl.R_STATE_FILE])) != texts[lcl.R_STATE_FILE]
                or bc.bc_state_to_text(bc.bc_state_from_text(texts[lcl.BC_STATE_FILE])) != texts[lcl.BC_STATE_FILE]):
            raise RuntimeError("a council side text does not re-parse to itself; nothing written")
        hashes = [(name, sha256_bytes(texts[name].encode("utf-8"))) for name in SIDE_FILES]
        texts[STAMP_FILE] = stamp_text(game_id, seq, hashes, shadow_size(self.folder) + len(shadow.encode("utf-8")))
        tail = " knobs=%d ops=%d shadow_rows=%d" % (len(seats), cstate.ops + bcstate.ops, shadow.count("\n"))
        if note:
            tail += " " + note
        if self.dry_run:
            return "COUNCIL_DRY mode=%s gap=%d%s" % (mode, gap, tail)
        texts[SHADOW_FILE] = shadow
        commit(self.folder, game_id, seq, texts)
        tail += " ms=%d" % int((time.perf_counter() - started) * 1000)
        if mode == "FIRST_USE":
            return "COUNCIL_FIRST_USE seq=%d snapshot_games=%d%s" % (seq, snapshot_games, tail)
        if mode == "GAP":
            return "COUNCIL_GAP n=%d closed=%d seq=%d%s" % (gap, closed, seq, tail)
        return "COUNCIL_OK seq=%d%s" % (seq, tail)


# ---------------------------------------------------------------- visibility (Q1 condition)

def council_counts(log_path, game_id=None):
    """{ok, first, gap, replay, refused, error}: the COUNCIL_ lines of the fit log (one game's, or all). A missing log counts zero."""
    counts = {key: 0 for _kind, key in SUMMARY}
    names = dict(SUMMARY)
    try:
        with open(log_path, "r", encoding="utf-8") as handle:
            lines = handle.read().split("\n")
    except FileNotFoundError:
        return counts
    for line in lines:
        m = LOG_LINE.match(line)
        if m is None or (game_id is not None and m.group("game") != game_id):
            continue
        key = names.get(m.group("kind"))
        if key is not None:
            counts[key] += 1
    return counts


def summary_line(counts):
    """The post_game summary (Fable rider on F1: gap= included)."""
    return "council: " + " ".join("%s=%d" % (key, counts[key]) for _kind, key in SUMMARY)
