#!/usr/bin/env python3
"""LEARN-ALL-02 P1c: the DEV fitter. ONE bounded learning step per DEV bot game, applied in game order, never in a batch.

This is the python mirror of the DEV half of the learner, OpenRA.Mods.Cameo.Dev/LearnAllTrainer.cs (LearnAllStep, LearnAllTrainer.ApplyGame) and of the read
side in OpenRA.Mods.Cameo/Traits/BotModules/LearnAll/LearnAllMath.cs. They are kept identical by tools/tests/learn_all_golden.json, which both test suites replay
(tools/tests/test_learn_all_fitter.py and LearnAllGoldenTest.cs). The release build has no training code: it only reads the snapshot this writes.

Learning contract (DESIGNER RULE, 2026-11-14 / 2026-11-19): every learned value is the geometric mean (G x F_own x E_eff x S_obs)^(1/4) of four
always-learning full-scale estimates; after EVERY bot game each takes a small bounded log-space step; nothing is ever reset or pulled toward G;
every own personality keeps its own table, a new personality starts from the global ("any") values; a knob with no evidence keeps its estimate.
Training exists only in DEV: the release build reads the committed snapshot (mods/cameo/ai/learned/learn_all.yaml) and never runs this.

Input (one game, from the DEV exposure writer, JSON lines, one record per (bot seat, game)):
  {"game_id": "<[A-Za-z0-9_.-]+>", "seq": <int game order, the same on every record of the game>, "seat": "<unique per game>", "personality": "rush",
   "own_faction": "gdi", "main_target": "nod" | null,
   "main_target_style": "boom" | null,
   "enemies": [{"faction": "nod", "weight": 1}],
   "knobs": [{"knob": "wave_role.frontline", "signal": 0.4 | null}]}
`signal` is the game's signed, bounded outcome in [-1, 1] (null = no evidence for that knob: the previous estimate is kept). `main_target` is the
faction the decision actually used as the main target. ALL seats of the game are combined in ONE step per axis per table (every personality present,
then the global "any" table). OBSERVED STYLE (Orchestrator ruling 2026-11-27): S_obs is the style the bot observed on the MAIN TARGET owner ONLY, and it takes the
WHOLE step (never split by enemy weight); `main_target_style` null = unseen = no S step and the decision value is the three-axis result. E_eff is unchanged:
geomean(the aggregate of all enemy players, counted per player, the main target faction). A style seeds from the pre-step team enemy value (per-seat enemy
factions + the main target). A 1v1 game behaves exactly as before.

Pipeline use (post-game plan step, after EVERY DEV game): python tools/ai/fit_learn_all.py --snapshot <work>/learn_all.yaml --receipt <game_dir>/Logs/learn_all_receipt.json --exposures <game_dir>/learn_all_exposure.jsonl
  (--snapshot is required and never the accepted file; a real step needs --receipt; an exposure-only run is --dry-run)
  (ONE run per game: every exposure file of that game, e.g. learn_all_exposure.jsonl AND unit_effect_exposure.jsonl, goes in the same --exposures list; a later run for the same game with a new knob is refused, exit 7)
Guards (exit codes): 3 = records of more than one game (no manual batch); 5 = invalid records (a missing, non-integer or mixed `seq`, a bad or missing
game_id, a duplicate or missing `seat`, a game already applied under another seq, a malformed main_target_style or enemy weight); 4 = `seq` not above the
snapshot's LastSeq (game order; LastSeq never decreases); 6 = the EXISTING snapshot is not a valid snapshot (bad root/version/entry, empty or truncated file):
the fitter NEVER replaces it with a fresh table (never reset), it refuses the step, leaves the bytes untouched and logs the refusal; 7 = the game is already closed
but the records would apply a (personality, knob) it never applied (chronological order: a closed game can only be replayed exactly, never extended).
NO-SIGNAL GAMES (user ruling 2026-11-29): a valid game whose records carry no finite signal at all is still CLOSED: its id and seq are recorded (Games, LastSeq),
no estimate changes and no Applied key is added. So the count of valid games (the Games entries) advances, the count of observations (the Applied keys) does not,
and a replay of the game is recognised (idempotent per game id; a later run that brings a signal for it is refused, exit 7). An invocation with NO records
and no receipt has no game id and closes nothing: a game without exposure lines cannot be told from a crashed one.
GAME RECEIPT (Orchestrator ruling 2026-11-30; fleet pending/LEARN_ALL_GAME_RECEIPT_SCHEMA_01.md + _02.md): the post-game step writes one receipt per VALID game,
`<attempt>/Logs/learn_all_receipt.json` = {"receipt": "learn_all_game", "version": 1, "game_id": "<game_uid>", "seq": <int >= 0>} and nothing else, and passes it
with --receipt. An invalid, void or crashed game gets no receipt. Receipt + no records: the game is CLOSED as zero-signal (Games, LastSeq; no estimate, no Applied
key; log CLOSED_NO_RECORDS). Receipt + records: game_id and seq must equal the records', else exit 5; then as without a receipt. A malformed receipt (unreadable,
not one JSON object, a missing, extra or wrong field) is exit 5. Every other guard applies to a receipt-only game unchanged (4, 5, 6, 7, 8; a replay is idempotent).
With a receipt, --exposures may be left out or name files that do not exist or are empty; the fit log and the `before` copy then go next to the receipt.
SEQ CLOCKS: a game with records has seq = unix seconds at world load (the DEV writer); a receipt-only game has no start time on record, so the post-game step
uses unix seconds of the game END (`recorded_utc`). The two mix safely and ONLY because games on one host never overlap: a game ends after its own start and
before the next game's start, so seq still rises strictly in game order. Two hosts feeding one snapshot would break this rule.
ONE WRITER: the read of the snapshot, the step and the replace run under an exclusive OS lock on `<snapshot>.lock` (released by the OS when the process ends,
so a crashed fitter leaves no stale lock; the file itself stays). A second fitter waits up to LOCK_WAIT_SECONDS, then exits 8 and changes nothing.
The new snapshot is written to a temp file with a unique name and moved into place.
A (game, personality, knob) that was already applied is skipped (idempotent). A MISSING snapshot file is the one first-use case (empty table).
The write is atomic (temp file + fsync + replace) after the new text re-parses to the same table; the prior snapshot is kept as learn_all.before.<game>.yaml and every
refusal / write is appended to learn_all_fit.log, both next to the exposure file (the DEV game folder). Enemy `weight` = number of enemy players that entry stands for
(per-player counting, 1..64): the E_eff seed expands it, exactly as the runtime reader sees one entry per player. No main target (null, empty or a Random pick) = the all-enemy aggregate alone (never a pull toward global; no enemies either = global), as the runtime.
"""
import argparse
import contextlib
import datetime
import json
import math
import os
import re
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "audit"))
import miniyaml  # noqa: E402

ONE = 1000
STORE_MIN = 50
STORE_MAX = 20000
RATE = 0.04
MAX_LOG_STEP = 0.08
ANY = "any"
ROOT = "BotLearnAll"
# LEARN_COUNCIL step 5a (LEARN_COUNCIL_01_DESIGN_02 section 8, additive v2 keys): VERSION 2 knows the knob child MapW@<feature id> (R's weight, micro-log per
# normalised feature unit) and the top-level FeatureContract (16 lower-case hex) and Champion (A4 | A5). A table with no v2 content is still written as the
# Version 1 bytes (BASE_VERSION), so the shared golden learn_all_golden.json (the C# writer, which stays at Version 1) keeps pinning the same text; a table
# with any v2 content is written as Version 2 and then always carries Champion (A4 unless it was read as A5). The C# reader stays at Version 1, so it reads
# a v2 file under the Parse rule: every known v1 entry exactly, every v2 key kept opaque.
VERSION = 2
BASE_VERSION = 1
V2_SINCE = 2
CHAMPIONS = ("A4", "A5")
MAPW_PREFIX = "MapW@"
MAPW_MAX = 10 ** 9
DEFAULT_SNAPSHOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "mods", "cameo", "ai", "learned", "learn_all.yaml")


def same_path(a, b):
    """True when a and b name one file. realpath + normcase catches spelling and symlink aliases; samefile (when both exist) also catches
    hardlinks and 8.3 short names, which realpath does not resolve on Windows."""
    if os.path.normcase(os.path.realpath(a)) == os.path.normcase(os.path.realpath(b)):
        return True
    return os.path.exists(a) and os.path.exists(b) and os.path.samefile(a, b)


def clamp_store(v):
    return max(STORE_MIN, min(STORE_MAX, int(v)))


def _root_rounded(product, n):
    lo, hi = STORE_MIN, STORE_MAX
    while lo < hi:
        mid = lo + ((hi - lo + 1) >> 1)
        if mid ** n <= product:
            lo = mid
        else:
            hi = mid - 1
    if lo >= STORE_MAX:
        return STORE_MAX
    return lo + 1 if (product << n) >= (2 * lo + 1) ** n else lo


def geo_mean(values):
    if len(values) == 0:
        return ONE
    if len(values) == 1:
        return clamp_store(values[0])
    product = 1
    for v in values:
        product *= clamp_store(v)
    return _root_rounded(product, len(values))


def resolve(g, f, e, s):
    return geo_mean([g, f, e]) if s <= 0 else geo_mean([g, f, e, s])


def seed_style(g, f, e):
    return geo_mean([g, f, e])


def team_enemy(per_enemy, main):
    if len(per_enemy) == 0:
        return clamp_store(main)
    return geo_mean([geo_mean(per_enemy), main])


def step_next(current, signal):
    cur = clamp_store(current)
    if signal is None or isinstance(signal, bool) or not isinstance(signal, (int, float)) or math.isnan(signal) or math.isinf(signal):
        return cur
    s = max(-1.0, min(1.0, float(signal)))
    step = max(-MAX_LOG_STEP, min(MAX_LOG_STEP, RATE * s))
    return clamp_store(math.floor(cur * math.exp(step) + 0.5))


class Axes:
    def __init__(self):
        self.global_ = ONE
        self.own = {}
        self.enemy = {}
        self.style = {}
        # LEARN_COUNCIL step 1 (Parse rule): the children a NEWER snapshot version added that this fitter does not know, key -> raw lines (verbatim, tabs
        # included). Opaque: never read, never stepped; written back in key order after the known children (mirrors LearnKnobAxes.Extra).
        self.extra = {}
        # LEARN_COUNCIL step 5a: R's weights, feature id -> int micro-log per normalised unit (|w| <= MAPW_MAX). Written as MapW@<id> (v2). A key is
        # created only when its weight first steps away from 0 and is never deleted afterwards (it may hold 0 again), so the promoter's presence check
        # (history_loss) never sees a learned key disappear.
        self.mapw = {}

    def get_own(self, faction):
        return self.own.get(faction, self.global_) if faction is not None else self.global_

    def get_enemy(self, faction):
        return self.enemy.get(faction, self.global_) if faction is not None else self.global_

    def clone(self):
        """A copy of the four axes and of R's weights (LEARN_COUNCIL step 5a: a new personality table seeds R from "any" by A's own seed rule, design 01
        N-2). The opaque `extra` children belong to the stored entry they were read with and are never copied to another entry (a new personality table
        or a renamed knob starts from the axes and R's weights, without `extra`, as LearnKnobAxes.Clone / LearnAllTrainer.Copy). `mapw` is copied on every
        clone, also on a knob rename (Fable N3 on 11c6765b); A's step never reads it."""
        c = Axes()
        c.global_ = self.global_
        c.own = dict(self.own)
        c.enemy = dict(self.enemy)
        c.style = dict(self.style)
        c.mapw = dict(self.mapw)
        return c


class Table:
    def __init__(self):
        self.personalities = {}
        self.applied = set()
        self.games = {}  # game id -> seq (python-only bookkeeping, the C# reader ignores it)
        self.last_seq = None
        # The schema version the snapshot was read from (a new table: BASE_VERSION). The writer emits written_version() (versions are additive only).
        self.version = BASE_VERSION
        self.extra = {}  # LEARN_COUNCIL step 1: unknown top-level entries of a newer version, key -> raw lines, written back verbatim in key order
        # LEARN_COUNCIL step 5a (v2): the snapshot's champion (None = not written yet, reads as A4) and the 16-hex feature contract its MapW keys belong to.
        self.champion = None
        self.feature_contract = None

    def has_mapw(self):
        return any(axes.mapw for knobs in self.personalities.values() for axes in knobs.values())

    def has_v2_content(self):
        return self.champion is not None or self.feature_contract is not None or self.has_mapw()

    def written_version(self):
        """max(the version read, VERSION when the table holds a v2 key, else BASE_VERSION): a v1 table keeps its v1 bytes, a v2 key makes it v2."""
        return max(self.version, VERSION if self.has_v2_content() else BASE_VERSION)

    def extra_count(self):
        """The number of opaque entries held: every top-level one plus every opaque knob child (mirrors LearnTable.ExtraCount)."""
        return len(self.extra) + sum(len(axes.extra) for knobs in self.personalities.values() for axes in knobs.values())

    def find(self, personality, knob):
        if knob is None:
            return None
        if personality is not None and personality in self.personalities and knob in self.personalities[personality]:
            return self.personalities[personality][knob]
        return self.personalities.get(ANY, {}).get(knob)

    def resolve(self, personality, knob, own_faction, enemies, main_target, style):
        axes = self.find(personality, knob)
        if axes is None:
            return ONE
        # Mirror of LearnKnobAxes.EnemyEff: no main target (None / empty = Random) is the all-enemy aggregate alone; no enemies either = global.
        has_main = bool(main_target)
        if not enemies:
            enemy_eff = axes.get_enemy(main_target) if has_main else axes.global_
        else:
            per = [axes.get_enemy(x) for x in enemies]
            enemy_eff = team_enemy(per, axes.get_enemy(main_target)) if has_main else geo_mean(per)
        s = axes.style.get(style, 0) if style is not None else 0
        return resolve(axes.global_, axes.get_own(own_faction), enemy_eff, s)

    def is_applied(self, key):
        return key in self.applied


SCALE = 10 ** 9


def _q(x):
    """1e-9 quantization, symmetric half away from zero (mirrors LearnAllTrainer.Q), so seat sums are exact integers and order-free."""
    sign = (x > 0) - (x < 0)
    return sign * int(math.floor(abs(x) * SCALE + 0.5))


def seat_signal(signal):
    """R6 (LEARNING_MATHS_R6_DESIGN_NOTE_01 section 5): one seat's signal, clipped to the contract range [-1, 1] before it is quantized, summed or split
    by the enemy share (mirrors LearnAllTrainer.SeatSignal). In-range signals are unchanged."""
    return max(-1.0, min(1.0, float(signal)))


def out_of_range(seats):
    """The number of seats whose finite signal lies outside [-1, 1]: a producer bug, reported by apply_records (the step clips it)."""
    return sum(1 for s in seats if _finite(s.signal) and abs(float(s.signal)) > 1.0)


def _finite(signal):
    return isinstance(signal, (int, float)) and not isinstance(signal, bool) and not math.isnan(signal) and not math.isinf(signal)


class Seat:
    """One bot seat's view of one game for one knob (mirrors SeatObservation)."""

    def __init__(self, personality, own_faction, enemies, main_target, main_target_style, signal):
        self.personality = personality or None
        self.own_faction = own_faction
        self.enemies = list(enemies)  # [(faction, weight)]
        self.main_target = main_target
        self.main_target_style = main_target_style
        self.signal = signal


def _seat_enemy_eff(pre, enemies, main_target):
    """E_eff of one seat from the pre-step axes, exactly as the runtime reader sees it: one entry PER PLAYER (an entry with weight w stands for w players), and the
    main target's value (LearnKnobAxes.EnemyEff). NO main target (None / empty = a Random pick) is the all-enemy aggregate alone, never a pull toward global; no
    enemies and no main target = the global value. A real faction the table has not learned reads as the global value."""
    per = []
    for (f, w) in enemies:
        per.extend([pre.get_enemy(f)] * w)
    if not main_target:
        return geo_mean(per) if per else pre.global_
    main = pre.get_enemy(main_target)
    return main if not per else team_enemy(per, main)


def _add(mapping, key, contribution):
    s, n = mapping.get(key, (0, 0))
    mapping[key] = (s + _q(contribution), n + 1)


def _mean(pair):
    return pair[0] / (pair[1] * SCALE)


def _step_table(table, personality, knob, seats, sink=None):
    """sink (LEARN_COUNCIL step 4, optional): a dict that receives sink[personality] = the per-scope (sum of _q contributions, seat count) pairs this step used,
    keyed ("G",), ("own", f), ("enemy", f), ("style", s). It is written after the step and never read back here, so the step is identical with or without it."""
    existing = table.personalities.get(personality, {}).get(knob)
    if existing is not None:
        pre = existing.clone()
    elif personality != ANY and knob in table.personalities.get(ANY, {}):
        pre = table.personalities[ANY][knob].clone()
    else:
        pre = Axes()
    axes = existing if existing is not None else table.personalities.setdefault(personality, {}).setdefault(knob, pre.clone())

    global_sum = 0
    own_map, enemy_map, style_map, style_seeds = {}, {}, {}, {}
    for seat in seats:
        s = seat_signal(seat.signal)
        global_sum += _q(s)
        if seat.own_faction is not None:
            _add(own_map, seat.own_faction, s)
        enemies = [e for e in seat.enemies if e[1] > 0]
        total = sum(e[1] for e in enemies)
        if total == 0:
            continue
        share = {}
        for (faction, w) in enemies:
            if faction is not None:
                share[faction] = share.get(faction, 0.0) + float(w) / total
        for faction in share:
            _add(enemy_map, faction, s * share[faction])
        if seat.main_target_style is not None:
            # The WHOLE step goes to the main target owner's observed style (not split by weight); the seed is this seat's pre-step team enemy value.
            seed = seed_style(pre.global_, pre.get_own(seat.own_faction), _seat_enemy_eff(pre, enemies, seat.main_target))
            _add(style_map, seat.main_target_style, s)
            style_seeds.setdefault(seat.main_target_style, []).append(seed)

    axes.global_ = step_next(pre.global_, global_sum / (len(seats) * SCALE))
    for k in sorted(own_map):
        axes.own[k] = step_next(pre.get_own(k), _mean(own_map[k]))
    for k in sorted(enemy_map):
        axes.enemy[k] = step_next(pre.get_enemy(k), _mean(enemy_map[k]))
    for k in sorted(style_map):
        current = pre.style[k] if k in pre.style else geo_mean(style_seeds[k])
        axes.style[k] = step_next(current, _mean(style_map[k]))
    if sink is not None:
        record = {("G",): (global_sum, len(seats))}
        for name, mapping in (("own", own_map), ("enemy", enemy_map), ("style", style_map)):
            for k in mapping:
                record[(name, k)] = mapping[k]
        sink[personality] = record


def apply_game(table, game_id, knob, seats, sink=None):
    """Mirrors LearnAllTrainer.ApplyGame: all eligible seats of the game combined, one step per axis per table (each personality present, then 'any').
    sink: optional dict passed to every _step_table call (LEARN_COUNCIL step 4); None changes nothing."""
    if game_id is None or knob is None or not seats:
        return False
    valid = [s for s in seats if _finite(s.signal)]
    if not valid:
        return False
    targets = sorted({s.personality for s in valid if s.personality and s.personality != ANY}) + [ANY]
    changed = False
    for target in targets:
        key = "%s|%s|%s" % (game_id, target, knob)
        if table.is_applied(key):
            continue
        group = valid if target == ANY else [s for s in valid if s.personality == target]
        _step_table(table, target, knob, group, sink)
        table.applied.add(key)
        changed = True
    return changed


# ---------------------------------------------------------------- snapshot text (mirrors LearnAllSnapshot.Write / Parse)

def write_text(table, include_applied=True):
    """The deterministic snapshot text. LEARN_COUNCIL step 1 (Parse rule): the known entries first, then every opaque entry a newer version carried, verbatim
    in key order (a knob's after its known children, the top-level ones after every knob); Version = table.written_version().
    LEARN_COUNCIL step 5a: a knob's MapW@ children follow its Style@ children in key order; at Version >= 2 the top-level Champion (always) and FeatureContract
    (when set) follow every knob, sorted by key together with the opaque top-level entries."""
    version = table.written_version()
    out = [ROOT + ":\n", "\tVersion: %d\n" % version]
    if table.last_seq is not None:
        out.append("\tLastSeq: %d\n" % table.last_seq)
    if include_applied and table.games:
        out.append("\tGames:\n")
        for game in sorted(table.games):
            out.append("\t\t%s: %d\n" % (game, table.games[game]))
    if include_applied and table.applied:
        out.append("\tApplied:\n")
        for key in sorted(table.applied):
            out.append("\t\t%s:\n" % key)
    for personality in sorted(table.personalities):
        for knob in sorted(table.personalities[personality]):
            axes = table.personalities[personality][knob]
            out.append("\tKnob@%s__%s:\n" % (personality, knob))
            out.append("\t\tGlobal: %d\n" % axes.global_)
            for k in sorted(axes.own):
                out.append("\t\tOwn@%s: %d\n" % (k, axes.own[k]))
            for k in sorted(axes.enemy):
                out.append("\t\tEnemy@%s: %d\n" % (k, axes.enemy[k]))
            for k in sorted(axes.style):
                out.append("\t\tStyle@%s: %d\n" % (k, axes.style[k]))
            for k in sorted(axes.mapw):
                out.append("\t\t%s%s: %d\n" % (MAPW_PREFIX, k, axes.mapw[k]))
            for k in sorted(axes.extra):
                out.extend(line + "\n" for line in axes.extra[k])
    tail = dict(table.extra)
    if version >= V2_SINCE:
        # A known v2 key is never opaque at Version >= 2, so it cannot collide with an opaque entry.
        assert "Champion" not in tail and "FeatureContract" not in tail
        tail["Champion"] = ["\tChampion: %s" % (table.champion or "A4")]
        if table.feature_contract is not None:
            tail["FeatureContract"] = ["\tFeatureContract: %s" % table.feature_contract]
    for k in sorted(tail):
        out.extend(line + "\n" for line in tail[k])
    return "".join(out)


# LEARN_COUNCIL step 1 (Parse rule, LEARN_COUNCIL_01_DESIGN_02 section 8). The keys of schema learn_all_v1; a key is the text before the first ':' (trimmed),
# as MiniYaml reads it. Known entries are read the same in every version; in a NEWER version every other key is opaque data, kept and written back.
KNOWN_TOP_LEVEL = ("Version", "LastSeq", "Games", "Applied")
KNOB_FIELD_PREFIXES = ("Own@", "Enemy@", "Style@")
# LEARN_COUNCIL step 5a: the keys schema learn_all_v2 adds. They are known only in a file of Version >= 2; in a Version 1 file they stay unknown, so a v1
# file reads exactly as before (the lenient reader ignores them, the strict one refuses them as damage).
V2_TOP_LEVEL = ("Champion", "FeatureContract")
FEATURE_CONTRACT_HEX = re.compile(r"^[0-9a-f]{16}\Z")


def _entry_key(body):
    return body.split(":", 1)[0].strip()


def _is_known_top_level(key, version=BASE_VERSION):
    return key in KNOWN_TOP_LEVEL or key.startswith("Knob@") or (version >= V2_SINCE and key in V2_TOP_LEVEL)


def _is_known_knob_field(key, version=BASE_VERSION):
    return key == "Global" or key.startswith(KNOB_FIELD_PREFIXES) or (version >= V2_SINCE and key.startswith(MAPW_PREFIX))


def _mapw_id_ok(fid):
    return bool(fid) and GAME_ID.match(fid) is not None


def _depth(line):
    return len(line) - len(line.lstrip("\t"))


def _child_groups(raw_children):
    """The raw lines below one knob head, grouped per child: a depth-2 line starts a group and the deeper lines after it belong to it."""
    groups = []
    for ln in raw_children:
        if _depth(ln) <= 2 or not groups:
            groups.append([ln])
        else:
            groups[-1].append(ln)
    return groups


def _read_knob_field(axes, c, version=BASE_VERSION):
    """One knob child body, read leniently as always: a value that is not a positive integer is dropped, never zero; an unknown name is ignored.
    At Version >= 2 a MapW@<id> child is read as a signed integer weight (0 included); a bad id, a non-integer or |w| > MAPW_MAX is dropped."""
    name, _, value = c.partition(":")
    if version >= V2_SINCE and name.startswith(MAPW_PREFIX):
        fid = name[len(MAPW_PREFIX):]
        try:
            w = int(value.strip())
        except ValueError:
            return
        if _mapw_id_ok(fid) and -MAPW_MAX <= w <= MAPW_MAX and fid not in axes.mapw:
            axes.mapw[fid] = w
        return
    try:
        v = int(value.strip())
    except ValueError:
        return
    if v <= 0:
        return
    v = clamp_store(v)
    if name == "Global":
        axes.global_ = v
    elif name.startswith("Own@"):
        axes.own[name[4:]] = v
    elif name.startswith("Enemy@"):
        axes.enemy[name[6:]] = v
    elif name.startswith("Style@"):
        axes.style[name[6:]] = v


def parse_text(text):
    """Returns the table (table.last_seq / table.games carry the python bookkeeping). Mirrors LearnAllSnapshot.Parse (Parse rule, LEARN_COUNCIL step 1):
    an empty text, a foreign root or a missing, non-integer or below-1 Version is UNREADABLE = an empty table (never zero); Version 1..VERSION is read as always;
    a NEWER version reads every known entry exactly as VERSION and keeps its unknown top-level entries and unknown knob children as opaque raw lines
    (table.extra, axes.extra; table.extra_count()), so it is never an empty table."""
    table = Table()
    if not text or not text.strip():
        return table
    lines = [ln.rstrip("\r\n") for ln in text.split("\n") if ln.strip() and not ln.lstrip().startswith("#")]
    if not lines or lines[0].strip() != ROOT + ":":
        return table
    entries, current = [], None
    for ln in lines[1:]:
        depth = _depth(ln)
        body = ln.strip()
        if depth == 1:
            current = (body, [], [ln])
            entries.append(current)
        elif depth >= 2 and current is not None:
            current[1].append(body)
            current[2].append(ln)
    version = None
    for head, _children, _raw in entries:
        if head.startswith("Version:"):
            # The FIRST Version entry decides, as in the C# reader (Fable N1, R_LEARN_COUNCIL_PARSE_539869D4_FABLE_01).
            try:
                version = int(head.split(":", 1)[1].strip())
            except ValueError:
                version = None
            break
    if version is None or version < 1:
        return Table()
    newer = version > VERSION
    table.version = version
    for head, children, raw in entries:
        if head.startswith("LastSeq:"):
            try:
                table.last_seq = int(head.split(":", 1)[1].strip())
            except ValueError:
                table.last_seq = None
        elif head == "Games:":
            for c in children:
                name, _, value = c.rpartition(":")
                try:
                    table.games[name.strip()] = int(value.strip())
                except ValueError:
                    continue
        elif head == "Applied:":
            for c in children:
                table.applied.add(c[:-1] if c.endswith(":") else c)
        elif head.startswith("Knob@") and head.endswith(":"):
            key = head[len("Knob@"):-1]
            split = key.find("__")
            if split <= 0 or split + 2 >= len(key):
                continue
            axes = table.personalities.setdefault(key[:split], {}).setdefault(key[split + 2:], Axes())
            if not newer:
                # Only the knob's depth-2 children, as the C# reader sees them; a deeper line is never a knob field (Fable N2).
                for group in _child_groups(raw[1:]):
                    if _depth(group[0]) == 2:
                        _read_knob_field(axes, group[0].strip(), version)
                continue
            # A newer version: each depth-2 child with the deeper lines below it is one MiniYaml node (as the C# reader sees it). A known child is read from
            # its own line; an unknown one is kept opaque with its knob (the first of a repeated key wins).
            for group in _child_groups(raw[1:]):
                body = group[0].strip()
                name = _entry_key(body)
                if _is_known_knob_field(name, version):
                    _read_knob_field(axes, body, version)
                elif name:
                    axes.extra.setdefault(name, group)
        elif version >= V2_SINCE and _entry_key(head) == "Champion":
            # v2 (step 5a): the first well-formed Champion entry wins; anything else is dropped (lenient, never an error).
            value = head.partition(":")[2].strip()
            if value in CHAMPIONS and table.champion is None:
                table.champion = value
        elif version >= V2_SINCE and _entry_key(head) == "FeatureContract":
            value = head.partition(":")[2].strip()
            if FEATURE_CONTRACT_HEX.match(value) and table.feature_contract is None:
                table.feature_contract = value
        elif newer:
            key = _entry_key(head)
            if key and not _is_known_top_level(key, version):
                table.extra.setdefault(key, raw)
    return table


class SnapshotError(Exception):
    """The existing snapshot is not a valid snapshot: the step is refused and the file is left untouched (never reset)."""


def parse_text_strict(text):
    """Strict parse for the FITTER and the promoter (the release reader keeps its lenient, never-zero parser). Any anomaly raises SnapshotError instead of being dropped.

    Parse rule (LEARN_COUNCIL step 1): Version must appear exactly once as an integer >= 1. At Version == VERSION every entry must be known (an unknown one is damage
    and is refused, exit 6 in the fitter). At a NEWER version the known entries are validated exactly as at VERSION and the unknown top-level entries and unknown
    knob children are kept opaque (their key must be well formed and unique; their lines below the head are not interpreted).
    Step 5a (v2 keys, known from Version 2 on): Champion once, A4 or A5; FeatureContract once, 16 lower-case hex; MapW@<id> unique per knob, id like a game id,
    a signed integer |w| <= 10^9; a MapW without a FeatureContract is refused. In a Version 1 file these keys are unknown entries (refused, as before)."""
    if text is None or not text.strip():
        raise SnapshotError("the snapshot file is empty")
    lines = [ln.rstrip("\r") for ln in text.split("\n") if ln.strip() and not ln.lstrip().startswith("#")]
    if lines[0] != ROOT + ":":
        raise SnapshotError("the snapshot root is not %s:" % ROOT)
    entries, current = [], None
    for ln in lines[1:]:
        depth = _depth(ln)
        body = ln.strip()
        if depth == 1:
            current = (body, [], [ln])
            entries.append(current)
        elif depth >= 2 and current is not None:
            # Deeper lines are legal only inside an opaque entry of a newer version; that is decided per entry once the version is known.
            if depth == 2:
                current[1].append(body)
            current[2].append(ln)
        else:
            raise SnapshotError("unexpected line depth %d: %r" % (depth, ln))

    def to_int(text_value, what):
        try:
            return int(text_value.strip())
        except ValueError:
            raise SnapshotError("%s is not an integer: %r" % (what, text_value))

    table = Table()
    singles, knob_keys = set(), set()
    versions = [to_int(head.split(":", 1)[1], "Version") for head, _children, _raw in entries if head.startswith("Version:")]
    if len(versions) != 1 or versions[0] < 1:
        raise SnapshotError("Version must appear exactly once and be an integer >= 1 (found %r)" % (versions,))
    newer = versions[0] > VERSION
    table.version = version = versions[0]

    def once(name):
        # Ambiguous persisted state is refused, never normalised: a repeated singleton header would silently overwrite the first.
        if name in singles:
            raise SnapshotError("duplicate %s block" % name)
        singles.add(name)

    def flat(raw):
        # A known entry has no line below depth 2, in every version.
        for ln in raw:
            if _depth(ln) > 2:
                raise SnapshotError("unexpected line depth %d: %r" % (_depth(ln), ln))

    def opaque_top_level(head):
        return newer and not _is_known_top_level(_entry_key(head), version)

    def opaque_key(body, where):
        key = _entry_key(body)
        if ":" not in body or not key:
            raise SnapshotError("malformed opaque entry in %s: %r" % (where, body))
        return key

    for head, children, raw in entries:
        knob_block = head.startswith("Knob@") and head.endswith(":")
        # Lines below depth 2 are checked per child in a newer knob block, and are free inside an opaque entry; everywhere else they are damage.
        if not (newer and knob_block) and not opaque_top_level(head):
            flat(raw)
        if head.startswith("Version:"):
            if children:
                raise SnapshotError("Version has children")
        elif head.startswith("LastSeq:"):
            once("LastSeq")
            if children:
                raise SnapshotError("LastSeq has children")
            seq = to_int(head.split(":", 1)[1], "LastSeq")
            if seq < 0:
                raise SnapshotError("LastSeq is negative")
            table.last_seq = seq
        elif head == "Games:":
            once("Games")
            for c in children:
                name, sep, value = c.rpartition(":")
                if not sep or not name.strip():
                    raise SnapshotError("malformed Games entry: %r" % c)
                name = name.strip()
                if not GAME_ID.match(name):
                    raise SnapshotError("Games entry %r is not a game id" % name)
                if name in table.games:
                    raise SnapshotError("duplicate Games entry %r" % name)
                game_seq = to_int(value, "Games entry " + name)
                if game_seq < 0:
                    raise SnapshotError("Games entry %r has a negative sequence" % name)
                table.games[name] = game_seq
        elif head == "Applied:":
            once("Applied")
            for c in children:
                if not c.endswith(":") or c.count("|") != 2 or not c[:-1].strip():
                    raise SnapshotError("malformed Applied entry: %r" % c)
                if c[:-1] in table.applied:
                    raise SnapshotError("duplicate Applied entry %r" % c)
                table.applied.add(c[:-1])
        elif knob_block:
            key = head[len("Knob@"):-1]
            split = key.find("__")
            if split <= 0 or split + 2 >= len(key):
                raise SnapshotError("malformed knob key: %r" % head)
            if key in knob_keys:
                raise SnapshotError("duplicate knob block %r" % head)
            knob_keys.add(key)
            axes = table.personalities.setdefault(key[:split], {}).setdefault(key[split + 2:], Axes())
            seen_global = False
            seen_fields = set()
            known = children
            if newer:
                # Each depth-2 child with the deeper lines below it is one node: a known child is validated as at VERSION and has no line below it; an unknown
                # child is kept opaque with its knob, its key unique within the knob.
                known = []
                for group in _child_groups(raw[1:]):
                    if _depth(group[0]) != 2:
                        raise SnapshotError("unexpected line depth %d: %r" % (_depth(group[0]), group[0]))
                    body = group[0].strip()
                    name = _entry_key(body)
                    if _is_known_knob_field(name, version):
                        if len(group) > 1:
                            raise SnapshotError("unexpected line depth %d: %r" % (_depth(group[1]), group[1]))
                        known.append(body)
                    else:
                        name = opaque_key(body, head)
                        if name in axes.extra:
                            raise SnapshotError("duplicate opaque field %r in %s" % (name, head))
                        axes.extra[name] = group
            for c in known:
                name, sep, value = c.partition(":")
                if version >= V2_SINCE and name.startswith(MAPW_PREFIX):
                    # v2 (step 5a): R's weight, a signed integer |w| <= MAPW_MAX (0 allowed: a key, once created, is never deleted), id = a feature name.
                    fid = name[len(MAPW_PREFIX):]
                    if not _mapw_id_ok(fid):
                        raise SnapshotError("malformed MapW feature id in %s: %r" % (head, c))
                    w = to_int(value, "MapW value " + name) if sep else None
                    if w is None or not -MAPW_MAX <= w <= MAPW_MAX:
                        raise SnapshotError("MapW value missing or outside -%d..%d: %r" % (MAPW_MAX, MAPW_MAX, c))
                    if name in seen_fields:
                        raise SnapshotError("duplicate axis field %r in %s" % (name, head))
                    seen_fields.add(name)
                    axes.mapw[fid] = w
                    continue
                v = to_int(value, "knob value " + name) if sep else None
                if v is None or not STORE_MIN <= v <= STORE_MAX:
                    raise SnapshotError("knob value missing or outside the store domain %d..%d: %r" % (STORE_MIN, STORE_MAX, c))
                if name in seen_fields:
                    raise SnapshotError("duplicate axis field %r in %s" % (name, head))
                seen_fields.add(name)
                if name == "Global":
                    axes.global_, seen_global = v, True
                elif name.startswith("Own@") and len(name) > 4:
                    axes.own[name[4:]] = v
                elif name.startswith("Enemy@") and len(name) > 6:
                    axes.enemy[name[6:]] = v
                elif name.startswith("Style@") and len(name) > 6:
                    axes.style[name[6:]] = v
                else:
                    raise SnapshotError("unknown knob field: %r" % c)
            if not seen_global:
                raise SnapshotError("knob %s has no Global value" % head)
        elif version >= V2_SINCE and _entry_key(head) == "Champion":
            once("Champion")
            if children:
                raise SnapshotError("Champion has children")
            value = head.partition(":")[2].strip()
            if value not in CHAMPIONS:
                raise SnapshotError("Champion must be one of %s: %r" % ("|".join(CHAMPIONS), head))
            table.champion = value
        elif version >= V2_SINCE and _entry_key(head) == "FeatureContract":
            once("FeatureContract")
            if children:
                raise SnapshotError("FeatureContract has children")
            value = head.partition(":")[2].strip()
            if not FEATURE_CONTRACT_HEX.match(value):
                raise SnapshotError("FeatureContract must be 16 lower-case hex digits: %r" % head)
            table.feature_contract = value
        elif opaque_top_level(head):
            key = opaque_key(head, ROOT)
            if key in table.extra:
                raise SnapshotError("duplicate opaque entry %r" % key)
            table.extra[key] = raw
        else:
            # Same version: an unknown entry is damage. Any version: a known key in a shape the schema does not have (e.g. "Games: 5") is damage.
            raise SnapshotError("unknown top-level entry: %r" % head)
    # Sequence state must be consistent: games are applied in order, so LastSeq is exactly the largest game sequence; applied keys belong to a recorded game.
    stray = sorted({k.split("|", 1)[0] for k in table.applied} - set(table.games))
    if stray:
        # Also for an Applied-only snapshot: an applied key of a game with no recorded sequence would make a later run misjudge that game as open or closed.
        raise SnapshotError("Applied entries of games with no Games sequence: %s" % ", ".join(stray))
    if table.games:
        if table.last_seq is None or table.last_seq != max(table.games.values()):
            raise SnapshotError("LastSeq %r is not the largest Games sequence %d" % (table.last_seq, max(table.games.values())))
    elif table.last_seq is not None:
        raise SnapshotError("LastSeq is present but no game has a recorded sequence")
    if table.has_mapw() and table.feature_contract is None:
        # A weight without the contract it was learned under could be read against any feature set: refused, never guessed (step 5a).
        raise SnapshotError("MapW entries without a FeatureContract")
    return table


# ---------------------------------------------------------------- pipeline

def load_records(paths):
    records = []
    for path in paths:
        with open(path, "r", encoding="utf-8") as handle:
            for n, line in enumerate(handle, 1):
                line = line.strip()
                if not line:
                    continue
                try:
                    records.append(json.loads(line))
                except json.JSONDecodeError as exc:
                    raise SystemExit("%s:%d: not JSON (%s)" % (path, n, exc))
    return records


GAME_ID = re.compile(r"^[A-Za-z0-9_.\-]+\Z")
MAX_ENEMY_WEIGHT = 64


def _is_int(value):
    return isinstance(value, int) and not isinstance(value, bool)


def check_records(records):
    """Strict validation of ONE game's records. Returns (game_id, seq, error); error is None or (exit code, message)."""
    ids = {r.get("game_id") for r in records}
    if len(ids) != 1:
        return None, None, (3, "refused: %d games in one invocation (one step per game, never a batch): %s" % (len(ids), ", ".join(sorted(map(str, ids)))))
    game = next(iter(ids))
    if not isinstance(game, str) or not GAME_ID.match(game):
        return None, None, (5, "refused: game_id %r is missing or not [A-Za-z0-9_.-]+" % (game,))
    seqs = {r["seq"] if _is_int(r.get("seq")) and r["seq"] >= 0 else None for r in records}
    if None in seqs or len(seqs) != 1:
        return game, None, (5, "refused: game %s has a missing, non-integer, negative or mixed seq (every record needs the same integer seq)" % game)
    seats = [r.get("seat") for r in records]
    if any(not isinstance(x, str) or not x for x in seats) or len(set(seats)) != len(seats):
        return game, None, (5, "refused: game %s has a missing or duplicate seat id" % game)
    for r in records:
        knobs = r.get("knobs", [])
        names = [k.get("knob") if isinstance(k, dict) else None for k in knobs] if isinstance(knobs, list) else None
        if names is None or any(not isinstance(n, str) or not n for n in names) or len(set(names)) != len(names):
            return game, None, (5, "refused: game %s seat %s has a knobs value that is not a list of objects each with a knob name, or repeats a knob (an absent knobs key counts as no knobs)" % (game, r.get("seat")))
        enemies = r.get("enemies", [])
        for e in enemies if isinstance(enemies, list) else [None]:
            w = e.get("weight", 1) if isinstance(e, dict) else None
            if not _is_int(w) or not 1 <= w <= MAX_ENEMY_WEIGHT:
                return game, None, (5, "refused: game %s seat %s has an enemy entry that is not an object with a weight 1..%d (the players it stands for)" % (game, r.get("seat"), MAX_ENEMY_WEIGHT))
        pers = r.get("personality")
        if pers is not None and (not isinstance(pers, str) or "__" in pers):
            return game, None, (5, "refused: game %s seat %s has a personality %r that is not a string without '__' (the snapshot key is personality__knob)" % (game, r.get("seat"), pers))
        mts = r.get("main_target_style")
        if mts is not None and (not isinstance(mts, str) or not GAME_ID.match(mts)):
            return game, None, (5, "refused: game %s seat %s has a main_target_style %r that is not null or [A-Za-z0-9_.-]+ (it becomes a Style@ key)" % (game, r.get("seat"), mts))
    return game, next(iter(seqs)), None


RECEIPT_KIND = "learn_all_game"
RECEIPT_VERSION = 1
RECEIPT_FIELDS = {"receipt", "version", "game_id", "seq"}


def load_receipt(path):
    """Strict read of ONE game receipt. Returns (game_id, seq, error); error is None or (5, message). Nothing is normalised or guessed."""
    def bad(why):
        return None, None, (5, "refused: the receipt %s is not valid (%s)" % (path, why))

    try:
        with open(path, "r", encoding="utf-8") as handle:
            text = handle.read()
    except (OSError, UnicodeDecodeError) as exc:
        return bad("it could not be read: %s" % exc)
    try:
        data = json.loads(text)
    except json.JSONDecodeError as exc:
        return bad("not one JSON value: %s" % exc)
    if not isinstance(data, dict):
        return bad("not a JSON object (one receipt, one game)")
    if set(data) != RECEIPT_FIELDS:
        return bad("its fields must be exactly %s, found %s" % (", ".join(sorted(RECEIPT_FIELDS)), ", ".join(sorted(map(str, data))) or "none"))
    if data["receipt"] != RECEIPT_KIND:
        return bad("receipt is %r, not %r" % (data["receipt"], RECEIPT_KIND))
    if not _is_int(data["version"]) or data["version"] != RECEIPT_VERSION:
        return bad("version is %r, not %d" % (data["version"], RECEIPT_VERSION))
    if not isinstance(data["game_id"], str) or not GAME_ID.match(data["game_id"]):
        return bad("game_id %r is not [A-Za-z0-9_.-]+" % (data["game_id"],))
    if not _is_int(data["seq"]) or data["seq"] < 0:
        return bad("seq %r is not an integer >= 0" % (data["seq"],))
    return data["game_id"], data["seq"], None


def seats_by_knob(records):
    """Groups the records of one game by knob into Seat lists (every seat of the game, in one step)."""
    result = {}
    for rec in records:
        enemies = [(e.get("faction"), int(e.get("weight", 1))) for e in rec.get("enemies", [])]
        for k in rec.get("knobs", []):
            result.setdefault(k["knob"], []).append(Seat(rec.get("personality"), rec.get("own_faction"), enemies, rec.get("main_target"), rec.get("main_target_style"), k.get("signal")))
    return result


def actionable_keys(game, records):
    """The (game|personality|knob) keys apply_records WOULD apply for these records (a knob needs at least one finite signal; every distinct personality + 'any')."""
    keys = set()
    for knob, seats in seats_by_knob(records).items():
        valid = [x for x in seats if _finite(x.signal)]
        if not valid:
            continue
        for target in {x.personality for x in valid if x.personality and x.personality != ANY} | {ANY}:
            keys.add("%s|%s|%s" % (game, target, knob))
    return keys


def missing_signals(records):
    """The (seat, knob) entries of one game that carry no finite signal: missing or insufficient evidence, never a step."""
    return sum(1 for seats in seats_by_knob(records).values() for seat in seats if not _finite(seat.signal))


def stored_values(table):
    """Every stored estimate by (personality, knob, field), for the diagnostic count of values a game actually moved."""
    values = {}
    for personality, knobs in table.personalities.items():
        for knob, axes in knobs.items():
            values[(personality, knob, "Global")] = axes.global_
            for prefix, mapping in (("Own@", axes.own), ("Enemy@", axes.enemy), ("Style@", axes.style)):
                for k, v in mapping.items():
                    values[(personality, knob, prefix + k)] = v
    return values


def clamp_hold(records, read_rows):
    """LEARN-CLAMP-STOP-01 (Orchestrator ruling 12-23): no step further in a direction the knob's own clamp already holds.

    read_rows are the game's end-phase read-proof knob rows. When a seat played a knob at its upper bound (resolved >= max) its positive
    signal is dropped to None, at its lower bound (resolved <= min) its negative signal; the other direction steps as always. Stored values
    are not touched here or anywhere else. A knob without a seam row (resolved_by_seam is not true) is left as it is.
    Returns (records, held): the input records are not changed; held lists (seat, knob) for the log.
    """
    bounds = {}
    for row in read_rows:
        if not (isinstance(row, dict) and row.get("phase") == "end" and row.get("kind") == "knob" and row.get("resolved_by_seam") is True):
            continue
        values = (row.get("resolved"), row.get("min"), row.get("max"))
        if all(_is_int(v) for v in values) and values[1] < values[2]:
            bounds[(row.get("game_id"), row.get("seat"), row.get("key"))] = values

    held = []
    out = []
    for record in records:
        knobs = []
        for entry in record.get("knobs", []):
            at = bounds.get((record["game_id"], record["seat"], entry["knob"]))
            signal = entry.get("signal")
            if at and _finite(signal) and ((signal > 0 and at[0] >= at[2]) or (signal < 0 and at[0] <= at[1])):
                held.append((record["seat"], entry["knob"]))
                entry = dict(entry, signal=None)
            knobs.append(entry)
        out.append(dict(record, knobs=knobs))
    return out, held


def clamp_rows(path):
    """The read-proof rows the clamp stop reads. A file that cannot be read holds nothing: it is warned about, and the council still reports it."""
    if path is None:
        return []
    try:
        with open(path, "r", encoding="utf-8") as handle:
            return [json.loads(line) for line in handle if line.strip()]
    except (OSError, ValueError) as exc:
        print("warning: the read proof %s could not be read for the clamp stop (%s); no signal is held" % (path, exc), file=sys.stderr)
        return []


def apply_records(table, game, records):
    """Applies every knob of ONE (validated) game. Returns the number of (personality, knob) steps taken."""
    steps = 0
    grouped = seats_by_knob(records)
    for knob in sorted(grouped):
        before = len(table.applied)
        bad = out_of_range(grouped[knob])
        if bad:
            print("warning: game %s knob %s: %d seat signal(s) outside [-1, 1] were clipped (a producer bug)" % (game, knob, bad), file=sys.stderr)
        if apply_game(table, game, knob, grouped[knob]):
            steps += len(table.applied) - before
    return steps


# S11 ENGAGE-QUOTE (pending/S11_ENGAGE_QUOTE_DESIGN_01.md 164e6f17; Fable R_S11_ENGAGE_QUOTE_DESIGN_01_164E6F17_01 C1, C2, O1): a renamed knob keeps what it learned.
# new key -> the superseded keys it seeds from, in order (the registry row's seed_from field; tools/tests/test_engage_quote_seed.py pins that they agree).
# Commit 1 renames only the F1d key; Frontrunner's commit 2 adds crawl.contest_line_permille in front, so the crawl key seeds first where both exist.
SEED_FROM = {
    "army.engage_line_permille": ("tl.engage_line_permille",),
    "bb.crawl_minimum_gain": ("CrawlMinimumGain",),
    "bb.crawl_loss_memory": ("CrawlLossMemory",),
    "bb.crawl_loss_radius": ("CrawlLossRadius",),
    "bb.crawl_rank_visits": ("CrawlRankVisits",),
    "bb.place_anywhere_cells_per_tick": ("PlaceAnywhereCellsPerTick",),
    "ref.siteless_hold_ticks": ("RefinerySitelessHoldTicks",),
}


REGISTRY = Path(__file__).with_name("learnables.yaml")
# M9.01 P1 (route row 8, "every learnable wired or frozen"): a row that is not wired is held. A planned row has no consumer yet and a superseded row
# only seeds its successor (SEED_FROM reads the stored values, so the seed still happens); neither may take a step.
HELD_STATES = ("frozen", "planned", "superseded")


def training_inputs(records, *, test_unregistered_knobs=()):
    """Hold frozen, planned and superseded signals one by one and refuse a game that carries an unregistered signal (M9.01 admission).

    Orchestrator ruling 2026-12-22, one rule: a held signal is never stepped, is named with its count, and the game still counts (a step after
    every game); a finite signal for a key the registry does not know is a registry fault, so the whole game is refused and the key is named.
    A key is known by its row key, by the row's knob alias, or by a family row whose key or alias ends in ".<type>" (longest prefix wins).
    test_unregistered_knobs is for test fixtures only: no command-line path sets it, and it never admits a key the registry holds.
    """
    try:
        roots = miniyaml.load_text(REGISTRY.read_text(encoding="utf-8-sig"), str(REGISTRY))
        sections = [node for node in roots if node.key == "learnables"]
        if len(sections) != 1 or not sections[0].children:
            raise ValueError("expected one nonempty learnables section")
        names, aliases, families, frozen = {}, {}, {}, set()
        for row in sections[0].children:
            states = [node.value for node in row.children if node.key == "state"]
            if row.key in names or len(states) != 1 or not states[0]:
                raise ValueError("missing or ambiguous state for " + row.key)
            state = states[0]
            names[row.key] = state
            alias = row.get("knob")
            if alias:
                aliases.setdefault(alias, state)
            for key in (row.key, alias):
                if key and key.endswith(".<type>"):
                    prefix = key[:-6]
                    if families.setdefault(prefix, state) != state:
                        raise ValueError("ambiguous state for family " + prefix)
            if state.startswith(HELD_STATES):
                frozen.add(row.key)
                if alias:
                    frozen.add(alias)
                frozen.update(SEED_FROM.get(row.key, ()))
    except (OSError, ValueError) as exc:
        raise SnapshotError("learnability registry unreadable: " + str(exc)) from exc

    prefixes = sorted(families, key=len, reverse=True)

    def state_for(key):
        """The registry state of a signal key, or "" when the registry does not know it."""
        if key in names:
            return names[key]
        if key in aliases:
            return aliases[key]
        return next((families[prefix] for prefix in prefixes if key.startswith(prefix) and len(key) > len(prefix)), "")

    def blocked(key):
        return key in frozen or state_for(key).startswith(HELD_STATES)

    unknown = sorted({item["knob"] for record in records for item in record.get("knobs", [])
                      if _finite(item.get("signal")) and not blocked(item["knob"]) and not state_for(item["knob"])
                      and item["knob"] not in test_unregistered_knobs})
    if unknown:
        raise SnapshotError("unregistered training signal, the game is refused until tools/ai/learnables.yaml has a row for: " + ", ".join(unknown))

    counts = {}
    for record in records:
        for item in record.get("knobs", []):
            if blocked(item["knob"]):
                counts[item["knob"]] = counts.get(item["knob"], 0) + 1
    held = sorted(counts)
    if held:
        print("frozen registry knobs kept unchanged: " + ", ".join(held), file=sys.stderr)
        detail = ", ".join("%s=%d (%s)" % (key, counts[key], state_for(key) or "seed source of a held row") for key in held)
        print("held signals not stepped: %d (%s)" % (sum(counts.values()), detail), file=sys.stderr)
        records = [dict(record, knobs=[item for item in record.get("knobs", []) if not blocked(item["knob"])])
                   for record in records]
    return records, {key: sources for key, sources in SEED_FROM.items() if not blocked(key)}


def seed_superseded(table, seed_from=None):
    """One-time seed of a successor knob from its superseded keys, never an alias and never a reset (USER learning rule; Fable C1).

    Per personality table (each own personality and "any") and per stored scope of the knob: global, every own faction, every enemy faction and every observed
    style. Where the new key has NO entry for that personality, the whole entry of the first old key that has one is copied (all four axes). Where the new key
    already has an entry (it was stepped, so its global is its own learned value), only the own / enemy / style scopes it lacks are copied, from the first old key
    holding them (after a whole-entry copy the later old keys fill the scopes the first one lacks, the same way). Nothing the new key holds is replaced and the old entries are never touched, so a second call changes nothing (idempotent).
    The LearnAll table stores estimates only, no per-scope sample count; the per-game evidence (Applied keys "game|personality|knob") stays with the old key, so a
    closed game still replays exactly (exit 7 guard). Returns the number of (personality, scope) values copied.
    """
    copied = 0
    for new_key, old_keys in sorted((SEED_FROM if seed_from is None else seed_from).items()):
        for personality in sorted(table.personalities):
            knobs = table.personalities[personality]
            olds = [knobs[k] for k in old_keys if k != new_key and k in knobs]
            if not olds:
                continue
            rest = olds
            if new_key not in knobs:
                knobs[new_key] = olds[0].clone()
                copied += 1 + len(olds[0].own) + len(olds[0].enemy) + len(olds[0].style)
                rest = olds[1:]
            target = knobs[new_key]
            for source in rest:
                for name in ("own", "enemy", "style"):
                    have, offer = getattr(target, name), getattr(source, name)
                    for scope in sorted(offer):
                        if scope not in have:
                            have[scope] = offer[scope]
                            copied += 1
    return copied


LOCK_WAIT_SECONDS = 60.0
LOCK_POLL_SECONDS = 0.1


class LockBusy(Exception):
    pass


def acquire_lock(lock_path, wait_seconds):
    """Exclusive, non-inherited OS lock on one byte of the lock file. Returns the open handle; raises LockBusy after wait_seconds, OSError when the file cannot be opened."""
    handle = open(lock_path, "a+b")
    deadline = time.monotonic() + max(0.0, wait_seconds)
    while True:
        try:
            handle.seek(0)
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(handle.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            return handle
        except OSError:
            if time.monotonic() >= deadline:
                handle.close()
                raise LockBusy(lock_path)
            time.sleep(LOCK_POLL_SECONDS)


def release_lock(handle):
    try:
        handle.seek(0)
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)
        else:
            import fcntl
            fcntl.flock(handle.fileno(), fcntl.LOCK_UN)
    except OSError:
        pass
    finally:
        handle.close()


def main(argv=None, *, test_unregistered_knobs=()):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--exposures", nargs="*", default=[], help="exposure JSONL of ONE game (the post-game step passes that game's files); required unless --receipt is given")
    ap.add_argument("--receipt", help="the game receipt of ONE valid game (learn_all_receipt.json); with it a game without any exposure record is closed as zero-signal")
    ap.add_argument("--snapshot", default=None, help="the WORKING snapshot of this DEV run (required); the accepted file is never a target, promote_learn_all.py is its only writer")
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--council", action="store_true", help="DEV: record a council shadow after the A snapshot write")
    ap.add_argument("--read-proof", help="DEV with --council: this game's end-phase read proof JSONL")
    ap.add_argument("--batch", help="DEV with --council: id of the parallel batch that shared one played snapshot")
    ap.add_argument("--batch-pos", help="DEV with --batch: planned one-based position and size, i/n")
    ap.add_argument("--batch-origin", help="disk SHA-256 of the snapshot all games in this batch played")
    args = ap.parse_args(argv)
    if args.read_proof is not None and not args.council:
        ap.error("--read-proof needs --council")
    batch = None
    batch_args = (args.batch, args.batch_pos, args.batch_origin)
    if any(arg is not None for arg in batch_args):
        if not args.council or any(arg is None for arg in batch_args):
            ap.error("--batch, --batch-pos and --batch-origin must be supplied together with --council")
        where = re.fullmatch(r"([1-9][0-9]*)/([1-9][0-9]*)", args.batch_pos)
        if not GAME_ID.fullmatch(args.batch) or where is None:
            ap.error("invalid council batch id or --batch-pos (expected i/n)")
        position, size = map(int, where.groups())
        if position > size:
            ap.error("--batch-pos must be within its batch size")
        if not re.fullmatch(r"[0-9a-fA-F]{64}", args.batch_origin):
            ap.error("--batch-origin must be the played snapshot's SHA-256")
        batch = args.batch, position, size, args.batch_origin.lower()

    if args.snapshot is None:
        ap.error("--snapshot is required: a DEV step writes a working snapshot, never the accepted one (promote_learn_all.py)")
    if same_path(args.snapshot, DEFAULT_SNAPSHOT):
        print("refused: %s is the accepted snapshot; a step never writes it (promote_learn_all.py is the only writer); nothing was read or written" % args.snapshot, file=sys.stderr)
        return 2

    if not args.exposures and not args.receipt:
        ap.error("--exposures is required unless --receipt is given")
    if not args.dry_run and not args.receipt:
        print("refused: a real step requires --receipt (the game receipt of ONE valid game); exposure-only runs are --dry-run; nothing was read or written", file=sys.stderr)
        return 5
    if not args.receipt:
        missing = [p for p in args.exposures if not os.path.exists(p)]
        if missing:
            print("refused: exposure file %s is missing; a missing file is a writer failure (invalid input), not zero evidence; nothing was read or written" % missing[0], file=sys.stderr)
            return 5

    # With a receipt an exposure file may be absent (a game in which no bot wrote a line has no file at all). Without one a missing file is an error, as before.
    exposures = [p for p in args.exposures if os.path.exists(p)] if args.receipt else args.exposures
    records = load_records(exposures)
    receipt_game = receipt_seq = None
    if args.receipt:
        receipt_game, receipt_seq, error = load_receipt(args.receipt)
        if error is not None:
            print(error[1], file=sys.stderr)
            return error[0]
    elif not records:
        print("refused: the exposure files hold no records; an empty writer output is invalid input, not zero evidence (a valid zero-signal game is closed by its receipt); nothing was read or written", file=sys.stderr)
        return 5

    if records:
        game, seq, error = check_records(records)
        if error is not None:
            print(error[1], file=sys.stderr)
            return error[0]
        if args.receipt and (game, seq) != (receipt_game, receipt_seq):
            print("refused: the receipt is for game %s seq %d, the records are of game %s seq %d; nothing was read or written" % (receipt_game, receipt_seq, game, seq), file=sys.stderr)
            return 5
    else:
        game, seq = receipt_game, receipt_seq

    path = os.path.normpath(args.snapshot)
    folder = os.path.dirname(os.path.abspath(exposures[0] if exposures else args.receipt))
    log_path = os.path.join(folder, "learn_all_fit.log")

    def log(line):
        with open(log_path, "a", encoding="utf-8", newline="\n") as handle:
            handle.write("%s\t%s\t%s\n" % (datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), game, line))

    def refuse(code, message):
        print(message, file=sys.stderr)
        log("REFUSED exit=%d %s" % (code, message))
        return code

    hook = None
    shadow_records = records
    # LEARN-CLAMP-STOP-01: before the A step and before the council's clone step, so both see the same signals; the council shadow keeps the raw ones.
    records, clamp_held = clamp_hold(records, clamp_rows(args.read_proof))
    if clamp_held:
        line = "CLAMP_HELD n=%d %s" % (len(clamp_held), ", ".join("%s %s" % pair for pair in clamp_held[:20]))
        print(line, file=sys.stderr)
        if not args.dry_run:
            log(line)

    if args.council:
        try:
            import learn_council_hook
            hook = learn_council_hook.CouncilHook(path, log, read_proof=args.read_proof, dry_run=args.dry_run, batch=batch)
        except Exception as exc:
            line = "COUNCIL_ERROR %s %s" % (type(exc).__name__, " ".join(str(exc).split())[:400])
            print(line, file=sys.stderr)
            if not args.dry_run:
                with contextlib.suppress(Exception):
                    log(line)

    # One writer at a time: everything from the read of the snapshot to its replacement is under the lock.
    try:
        lock = acquire_lock(path + ".lock", LOCK_WAIT_SECONDS)
    except LockBusy:
        return refuse(8, "refused: another fitter holds %s.lock (waited %.1f s); nothing was read or written, run this game again" % (path, LOCK_WAIT_SECONDS))
    except OSError as exc:
        return refuse(6, "refused: the lock file of %s could not be opened (%s); the accepted snapshot was left untouched" % (path, exc))
    try:
        # A missing snapshot is the one first-use case. An EXISTING one must be a fully valid snapshot: never reset, never silently repaired.
        origin_text = None
        if os.path.exists(path):
            if hook is not None and batch is not None and batch[2] > 1:
                with open(path, "r", encoding="utf-8", newline="") as snapshot:
                    origin_text = snapshot.read()
                old_text = origin_text.replace("\r\n", "\n").replace("\r", "\n")
            else:
                old_text = open(path, "r", encoding="utf-8").read()
            try:
                table = parse_text_strict(old_text)
            except SnapshotError as exc:
                return refuse(6, "refused: the existing snapshot %s is not valid (%s); it was left untouched, no step was applied" % (path, exc))
        else:
            old_text, table = None, Table()

        try:
            records, seed_from = training_inputs(records, test_unregistered_knobs=test_unregistered_knobs)
        except SnapshotError as exc:
            return refuse(6, "refused: %s; snapshot unchanged" % exc)

        known = table.games.get(game)
        already = known is not None or any(k.startswith(game + "|") for k in table.applied)
        if known is not None and known != seq:
            return refuse(5, "refused: game %s was applied with seq %d, now seq %d" % (game, known, seq))
        if not already and table.last_seq is not None and seq <= table.last_seq:
            return refuse(4, "refused: game seq %d is not above the snapshot's LastSeq %d (games are applied in order)" % (seq, table.last_seq))
        if already:
            extra = sorted(actionable_keys(game, records) - table.applied)
            if extra:
                return refuse(7, "refused: game %s is already closed; it would newly apply %s (a closed game can only be replayed exactly, never extended)" % (game, ", ".join(extra)))

        # S11: a renamed knob starts from what its superseded key learned, per scope, before this game's step (idempotent; written only with a step).
        seed_superseded(table, seed_from)
        before = stored_values(table)
        steps = apply_records(table, game, records)
        if hook is not None:
            hook.capture(table)
        missing = missing_signals(records)
        if steps == 0 and already:
            print("game %s: already closed; snapshot unchanged" % game)
            if hook is not None:
                hook.replay()
            return 0
        # steps == 0 here = a valid game without any finite signal: it is closed (game count +1) with every estimate and the observation keys untouched.
        if steps == 0:
            # The S11 seed is written only with a step: a no-signal close starts again from the accepted snapshot, so it adds the game and nothing else.
            table = parse_text_strict(old_text) if old_text is not None else Table()
            before = stored_values(table)
        after = stored_values(table)
        moved = sum(1 for key, value in after.items() if before.get(key) != value)
        table.games[game] = seq
        table.last_seq = seq if table.last_seq is None else max(table.last_seq, seq)
        new_text = write_text(table)
        if args.dry_run:
            sys.stdout.write(new_text)
            if hook is not None:
                hook.finish(old_text, game, seq, records, seed_from, shadow_records, origin_text=origin_text)
            return 0
        try:
            if write_text(parse_text_strict(new_text)) != new_text:
                raise SnapshotError("the new snapshot does not re-parse to the same table")
        except SnapshotError as exc:
            return refuse(6, "refused: the new snapshot failed its own validation (%s); the accepted snapshot was left untouched" % exc)
        if old_text is not None:
            with open(os.path.join(folder, "learn_all.before.%s.yaml" % game), "w", encoding="utf-8", newline="\n") as handle:
                handle.write(old_text)
        tmp = "%s.%d.tmp" % (path, os.getpid())
        try:
            with open(tmp, "w", encoding="utf-8", newline="\n") as handle:
                handle.write(new_text)
                handle.flush()
                os.fsync(handle.fileno())
            os.replace(tmp, path)
        except OSError as exc:
            with contextlib.suppress(OSError):
                os.remove(tmp)
            return refuse(6, "refused: the snapshot could not be written (%s); the accepted snapshot was left untouched" % exc)
        if hook is not None:
            hook.finish(old_text, game, seq, records, seed_from, shadow_records, origin_text=origin_text)
        # Diagnostic counts only (never read back): observations = (personality, knob) steps, moved = stored values that changed, missing = entries without a finite signal.
        if not records:
            # A valid game (it has a receipt) in which no bot wrote an exposure line: closed, counted, nothing else.
            log("CLOSED_NO_RECORDS seq=%d games=%d snapshot=%s" % (seq, len(table.games), path))
            print("game %s: no exposure records; closed by its receipt without a step -> %s" % (game, path))
            return 0
        log("%s seq=%d steps=%d moved=%d missing=%d games=%d snapshot=%s" % ("APPLIED" if steps else "CLOSED_NO_SIGNAL", seq, steps, moved, missing, len(table.games), path))
        if steps:
            print("game %s: %d steps applied -> %s" % (game, steps, path))
        else:
            print("game %s: no signal; closed without a step (%d entries without evidence) -> %s" % (game, missing, path))
        return 0
    finally:
        release_lock(lock)


if __name__ == "__main__":
    sys.exit(main())
