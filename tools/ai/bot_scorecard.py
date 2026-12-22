#!/usr/bin/env python3
"""bot_scorecard.py - BOT MODULE SCORECARD (SC-1): one 0-100 score per bot module per game, a per-map baseline and a
regression flag (design pending/BOT_MODULE_SCORECARD_DESIGN_WORKHORSE_01.md, 20843d68). A measuring tool, not a gate.

Scoring (design section 3). Each metric m has a raw value v_m per bot per game and a band [bad, good] from
tools/ai/scorecard.yaml (measurement settings, not learnables): s_m = clamp(100 (v - bad) / (good - bad), 0, 100).
S_out = weighted mean of the module's outcome metrics with data, S_perf = the same over the perf metrics; either is
"partial" when less than half of its weight has data. Headline S = min(S_out, S_perf) when both exist. A module with no
outcome signal reads "N/A (no signal)", never 100. NO_DATA (unobserved engineer targets) and NO_DECISION_LOG retain
perf diagnostics without a headline. Aggregate = median over bots and games, spread = MAD.

Sources (C# writers at master fef4cb229; all read line by line, read-only):
  decision log  Logs/cameo-bot-decision-*.jsonl (BotDecisionLog.cs:82-151, schema v1: v, kind, t, module, ..., seq)
    state  module=modular_bot: seat, bot_module (label "Type@N"), window_from_tick, calls, us_total, us_max
           (ModularBot.DecisionLog.cs:149-157). Module states: unit_builder pick_counts (UnitBuilderBotModuleCA.
           DecisionLog.cs:198), squad_manager attack_counts (SquadManagerBotModuleCA.DecisionLog.cs), harvester
           tracked_harvesters/harvester_limit (HarvesterBotModuleCA.cs:386), support_power powers. <topic>_counts are
           per-window counts (BotDecisionReasonTracker.cs:61-75). Rows after a final_state marker are cached copies of
           earlier dumps (BotDecisionLogSink.cs:173) and are skipped.
    series cash, resources, income_since_last, harvesters, us (ModularBot.DecisionLog.cs:324-373).
    slow   module=<label>, seat, us >= 2000, tick-exact (ModularBot.SlowRow.cs); capped per 300-tick window
           (SlowRowWindow.cs), so counts are lower bounds; slow_cap.overflow > 0 adds note SLOW_ROWS_CAPPED.
    tick   module=decision_log: sink_tick_us + serialization_us + flush_us = the log's own per-tick cost
           (BotDecisionLogSink.cs:22-27). Scored as module "decision_log" with each seat's series us (no exclusion).
    decision rows: unit_builder topic=pick reason/bank; harvester anomaly (HarvesterBotModuleCA.cs:1125);
           mcv_expansion decision=mcv_produced|mcv_deploy_fail|safety_abort, mcv_id (ExpansionPlannerBotModule.
           DecisionLog.cs); crawl outcome (CrawlDecisionLog.cs:110, BaseBuilderQueueEvalCA.CrawlOutcome); engineer
           topic=capture decision=assigned|sent|ownership_changed|ended|refused|skipped (EngineerBotModule.cs:1608,
           EngineerCaptureRules.cs:192); support_power reason=fired, power; army_first building_hold|building_admit, item;
           base_repair repair_order|repair_hold.
  cameo-ai-matches.jsonl  player.seat "seat_<index+1>", stats.stats_timeline(_fields) banked, idle_queues
           (AiMatchLogWriterDev.cs:371-389, 432-510).
  cameo-ai-engagements.jsonl  seat, skirmish, outcome.enemy_killed_value/own_lost_value (EngagementLogBotModule.cs:1199-1296).
  cameo-ai-situations.jsonl  seat, tick, expansion.fields_harvested (AiSituationLogWriterDev.cs).
  cameo-ai-botpassive-<uid>-<InternalName>-<tick>.jsonl  record=health idle_combat_units, combat_units, stuck_squads
           (BotPassiveDiagnosticWriterCA.cs:566, CameoLogEvents.cs:359).
  cameo-ai-economy-health.jsonl  player = InternalName; BUILDING_QUEUE_IDLE via economy_invariants.analyze.
  learn_all_exposure_<uid>.jsonl  seat "seat_<index>" (0-based), knobs[].signal (LearnAllExposure.cs:25-37).
  debug.log  "AI (<client>): ENGDROP summary A= B= aborts= scans= tries_A= tries_B= (tick T)" (EngineerBotModule.cs:526-534)
           and "AI (<client>): seat=<InternalName> ..." lines (the client index -> InternalName pairing of a game).
           tries_A/tries_B count targets a drop trigger tried (EngineerBotModule.cs:1758-1763); scans counts visits that
           ran Trigger A's scan (EngineerBotModule.cs:807-809), i.e. passes, not targets, so it is not read.
  perf.log  "BotModuleTiming ... seat=<InternalName> scope=game module= total_ms= calls= max_ms= ge10ms=" (ModularBot.cs:961-967),
           used only for NO_DECISION_LOG games (perf only; max_ms there includes ticks 0-10).
NO_DECISION_LOG games (a matches record but no decision log; cameo-ai-matches.jsonl is cumulative, so most are old games)
are scored only with --include-no-dlog, and are never stored in a baseline, with or without that flag.
Seats: the decision log, matches, engagements and situations use the world.Players index. InternalName streams
(botpassive, economy-health, perf.log) are joined by natural-sort rank of the names against the sorted bot seats
(lobby slot order), checked against factions where known; a mismatch leaves those metrics at "no data".
debug.log holds every game of a session: ENGDROP lines are split into games where the world tick drops and used only
when there is one segment per decision log (ordered by file mtime); otherwise note ENGDROP_UNATTRIBUTED. The ENGDROP
index is a client index and NOT in seat order: each index maps to a seat through the seat lines of its own segment
(index -> InternalName) and the InternalName -> seat map above (a lone bot with one index needs no lookup). When that
fails (an index with no or several names, a shared host index, any other count) note ENGDROP_SHARED_INDEX: the
game-level tries feed only "targets seen", and capture attempts come from each seat's own capture rows, so
ZERO_ACTIVITY still works per seat. Engineer "targets seen" = any own capture row or tries_A + tries_B > 0 (not scans;
departs from design line 79 because scans counts passes).
Baselines (design section 4): <baseline dir>/<map_tag>.json, written only with --write-baseline, keep per-module
medians/MAD/n plus every bot-game's raw values, so a changed scorecard.yaml re-scores them instead of going stale.

Usage: python tools/ai/bot_scorecard.py <match dirs or Logs dirs...> [--map-tag X] [--baseline DIR] [--write-baseline]
           [--sha SHA] [--json] [--config PATH] [--include-no-dlog]
Never run while a game is open (playtest rule: no heavy parsing during play).
"""
from __future__ import annotations

import argparse
import bisect
import collections
import csv
import datetime
import hashlib
import json
import os
import pathlib
import re
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import ai_log_common as c  # noqa: E402

try:
    import economy_invariants  # noqa: E402
except ImportError:  # the metric degrades to "no data"
    economy_invariants = None

HERE = pathlib.Path(__file__).resolve().parent
DEFAULT_CONFIG = HERE / "scorecard.yaml"
DEFAULT_BASELINES = HERE / "scorecard_baselines"
SLOW_US = 2000  # ModularBot.SlowRowMinUs
TPM = 60000 / c.DEFAULT_TIMESTEP_MS  # nominal ticks per game minute
NA = "N/A (no signal)"
ENGDROP = re.compile(r"AI \((\d+)\): ENGDROP summary A=(\d+) B=(\d+) aborts=\d+ scans=(\d+)(?: tries_A=(\d+) tries_B=(\d+))?"
                     r".*\(tick (\d+)\)")
SEATLINE = re.compile(r"AI \((\d+)\): seat=(\S+)")
PERFLINE = re.compile(r"BotModuleTiming player=\S+ tick=(\d+) .*?seat=(\S+) scope=game module=(\S+) "
                      r"total_ms=([\d.]+) calls=\d+ max_ms=([\d.]+)")


# ── config ──────────────────────────────────────────────────────────────────────────────────────────────────────────
def _scalar(text: str):
    text = text.strip()
    if text.startswith("[") and text.endswith("]"):
        return [_scalar(p) for p in text[1:-1].split(",") if p.strip()]
    for kind in (int, float):
        try:
            return kind(text)
        except ValueError:
            pass
    return {"true": True, "false": False, "null": None}.get(text, text.strip("'\""))


def parse_yaml(text: str) -> dict:
    """The fixed subset scorecard.yaml uses (same approach as apply_increment_switches.load_spec): nested maps by
    indentation, scalars, inline [a, b] lists, full-line and ' #' comments."""
    root: dict = {}
    stack = [(-1, root)]
    for raw in text.splitlines():
        line = "" if raw.lstrip().startswith("#") else raw.split(" #", 1)[0].rstrip()
        if not line.strip():
            continue
        indent = len(line) - len(line.lstrip(" "))
        key, _, value = line.strip().partition(":")
        while stack[-1][0] >= indent:
            stack.pop()
        if value.strip():
            stack[-1][1][key.strip()] = _scalar(value)
        else:
            stack[-1][1][key.strip()] = child = {}
            stack.append((indent, child))
    return root


def config_hash(cfg: dict) -> str:
    return hashlib.sha256(json.dumps(cfg, sort_keys=True).encode("utf-8")).hexdigest()[:16]


def load_config(path: pathlib.Path) -> dict:
    return parse_yaml(path.read_text(encoding="utf-8"))


# ── readers ─────────────────────────────────────────────────────────────────────────────────────────────────────────
def iter_jsonl(path: pathlib.Path):
    """Stream one JSON object per line; a missing file or a bad line is skipped, never fatal."""
    try:
        with open(path, encoding="utf-8", errors="replace") as fh:
            for line in fh:
                line = line.strip()
                if not line:
                    continue
                try:
                    row = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if isinstance(row, dict):
                    yield row
    except OSError:
        return


def iter_lines(path: pathlib.Path, needle: str):
    try:
        with open(path, encoding="utf-8", errors="replace") as fh:
            for line in fh:
                if needle in line:
                    yield line
    except OSError:
        return


def strip_label(label) -> str:
    return str(label or "").split("@", 1)[0]


def parse_counts(text) -> dict:
    """'queued=5;refused_cash=2' -> {'queued': 5, 'refused_cash': 2}."""
    out = {}
    for part in str(text or "").split(";"):
        k, _, v = part.partition("=")
        if k and v.strip().lstrip("-").isdigit():
            out[k.strip()] = int(v)
    return out


def natural_key(name: str):
    return [int(p) if p.isdigit() else p for p in re.split(r"(\d+)", str(name))]


def new_perf() -> dict:
    return {"n": 0, "max": None, "ge5": 0, "slow": 0, "total": 0}


def perf_exact(p: dict, t: int, us, skip: int):
    """A tick-exact cost sample (slow row, sink tick row, series scan)."""
    p["n"] += 1
    if not isinstance(us, (int, float)) or t <= skip:
        return
    p["max"] = us if p["max"] is None else max(p["max"], us)
    p["ge5"] += us >= 5000
    p["slow"] += us >= SLOW_US


def perf_window(p: dict, r: dict, skip: int):
    """A 300-tick state window: us_max counts only when the window starts past the skip, or when it is under the slow
    threshold (every call >= 2 ms also has its own tick-exact slow row)."""
    p["n"] += 1
    p["total"] += r.get("us_total") or 0
    us_max = r.get("us_max")
    if isinstance(us_max, (int, float)) and ((r.get("window_from_tick") or 0) > skip or us_max < SLOW_US):
        p["max"] = us_max if p["max"] is None else max(p["max"], us_max)


def new_acc() -> dict:
    return {"series": [], "harv": [], "anomalies": 0, "picks": collections.Counter(), "pick_rows": [], "mcv": {},
            "crawl": collections.Counter(), "launch": [], "capture": collections.Counter(), "power": [], "army": [],
            "repair": collections.Counter()}


def observe(a: dict, r: dict, kind: str, mod: str, t: int):
    """Module rows of one seat -> small accumulators (the big row kinds are never stored)."""
    if kind == "state":
        if mod == "unit_builder" and "pick_counts" in r:
            a["picks"].update(parse_counts(r["pick_counts"]))
        elif mod == "harvester":
            a["harv"].append((t, r.get("tracked_harvesters"), r.get("harvester_limit")))
        elif mod == "squad_manager" and "attack_counts" in r:
            a["launch"].append((t, sum(n for k, n in parse_counts(r["attack_counts"]).items() if k.startswith("launch"))))
        elif mod == "support_power" and "powers" in r:
            a["power"].append((t, "state", r["powers"]))
    elif kind == "anomaly" and mod == "harvester":
        a["anomalies"] += 1
    elif kind == "decision":
        d = r.get("decision")
        if mod == "unit_builder" and r.get("topic") == "pick":
            a["pick_rows"].append((r.get("bank") or 0, r.get("reason")))
        elif mod == "mcv_expansion" and r.get("mcv_id") is not None:
            m = a["mcv"].setdefault(r["mcv_id"], {"produced": None, "last": t, "fails": 0})
            m["last"] = max(m["last"], t)
            if d == "mcv_produced" and m["produced"] is None:
                m["produced"] = t
            m["fails"] += d in ("mcv_deploy_fail", "safety_abort")
        elif mod == "crawl" and "outcome" in r:
            a["crawl"][r["outcome"]] += 1
        elif mod == "engineer" and r.get("topic") == "capture":
            a["capture"][d] += 1
        elif mod == "support_power" and r.get("reason") == "fired":
            a["power"].append((t, "fired", r.get("power")))
        elif mod == "army_first":
            a["army"].append((r.get("item"), d))
        elif mod == "base_repair":
            a["repair"][d] += 1


RECEIPT_OPEN_LIMIT = 16384
PLACEMENT_RECEIPT_CHANNEL = ("base_builder", "placement")


class PlacementReceipts:
    """One decision file's placement receipts, tracked before publishing any outcome counts."""

    def __init__(self, limit: int = RECEIPT_OPEN_LIMIT):
        self.limit = limit
        self.open = {}
        self.closed = {}
        self.conflicts = set()
        self.scopes = {}

    def add(self, row: dict, game_uid, started_utc) -> None:
        seat, issuer = row.get("seat"), row.get("issuer")
        if type(seat) is not int or seat < 0 or not isinstance(issuer, str) or not issuer:
            return

        scope = (seat, issuer)
        state = self.scopes.setdefault(scope, {"next": 1, "errors": collections.Counter(), "seal": None})
        errors = state["errors"]
        if not game_uid or not started_utc or (row.get("game_uid"), row.get("started_utc")) != (game_uid, started_utc):
            errors["game_mismatch"] += 1
            return
        if state["seal"] is not None:
            errors["late"] += 1
            return

        tick, sequence = row.get("t"), row.get("receipt_seq")
        if row.get("receipt_v") != 1 or type(tick) is not int or tick < 0 or type(sequence) is not int or sequence < 1:
            errors["invalid_row"] += 1
            return
        payload = {key: value for key, value in row.items() if key != "seq"}
        if sequence == state["next"] - 1:
            if payload != state.get("last"):
                errors["conflicting_duplicate"] += 1
                if state.get("last_key") is not None:
                    self.conflicts.add(state["last_key"])
            return
        if sequence != state["next"]:
            errors["sequence_gap"] += 1
            if sequence < state["next"]:
                return
        state["next"] = sequence + 1
        state["last"] = payload
        state["last_key"] = None

        phase = row.get("phase")
        if phase == "no_admissions":
            if sequence != 1 or issuer != "@seat":
                errors["invalid_seat_status"] += 1
                return
            state["no_admissions"] = True
            state["seal"] = (tick, tick)
            return
        if phase == "seal":
            start = row.get("covered_from")
            if type(start) is not int or not 0 <= start <= tick or row.get("complete") is not True:
                errors["incomplete_seal"] += 1
                return
            state["seal"] = (start, tick)
            return

        episode, generation = row.get("episode"), row.get("generation")
        if type(episode) is not int or type(generation) is not int or min(episode, generation) < 0:
            errors["invalid_key"] += 1
            return
        key = (scope, episode, generation)
        state["last_key"] = key
        previous = self.closed.get(key)
        admission = previous[0] if previous is not None else self.open.get(key)
        if phase == "admit":
            window_end = row.get("window_end")
            if type(window_end) is not int or window_end <= tick:
                errors["invalid_window"] += 1
                return
            facts = tuple(row.get(field) for field in ("enabled", "issuer_owned", "ready", "legal", "safe"))
            if any(type(fact) is not bool for fact in facts):
                errors["missing_eligibility"] += 1
                return
            current = (tick, window_end, facts)
            if admission is not None:
                if admission != current:
                    errors["conflicting_duplicate"] += 1
                    self.conflicts.add(key)
                return
            if len(self.open) >= self.limit:
                errors["open_cap"] += 1
                return
            self.open[key] = current
            return

        if phase in ("accept", "progress"):
            if key not in self.open or tick < admission[0]:
                errors["unpaired_progress"] += 1
            return
        if phase != "terminal":
            errors["unknown_phase"] += 1
            return
        if admission is None or tick < admission[0]:
            errors["unpaired_terminal"] += 1
            return
        outcome = row.get("outcome")
        source, observed_tick = row.get("observation_source"), row.get("observation_tick")
        confirmed_own, service_covered = row.get("confirmed_own"), row.get("service_covered")
        if outcome == "placed":
            observed = source == "own_observation" and type(observed_tick) is int and admission[0] <= observed_tick <= tick
            proved = confirmed_own is True and tick <= admission[1] and (source == "own_world_placement" or observed)
        elif outcome == "unserved":
            proved = (service_covered is True and source == "owner_service_receipt" and type(observed_tick) is int
                      and admission[1] <= observed_tick <= tick)
        else:
            proved = False
        proof = (outcome, source, observed_tick, confirmed_own, service_covered)
        terminal = (tick, outcome if proved else None, proof)
        if previous is not None:
            if previous[1] != terminal:
                errors["conflicting_duplicate"] += 1
                self.conflicts.add(key)
            return
        del self.open[key]
        self.closed[key] = (admission, terminal)

    def reports(self) -> dict:
        reports = {}
        eligible_by_scope = collections.defaultdict(list)
        for key, pair in self.closed.items():
            if key not in self.conflicts and all(pair[0][2]):
                eligible_by_scope[key[0]].append(pair)
        pending_by_scope = collections.Counter(key[0] for key, admission in self.open.items()
                                               if key not in self.conflicts and all(admission[2]))
        for (seat, issuer), state in sorted(self.scopes.items()):
            errors, seal = state["errors"].copy(), state["seal"]
            eligible = eligible_by_scope[(seat, issuer)]
            mature = []
            if seal is None:
                errors["missing_seal"] += 1
            else:
                start, end = seal
                for (admit_tick, window_end, _), (terminal_tick, outcome, _) in eligible:
                    if admit_tick < start or window_end > end or terminal_tick > end:
                        errors["uncovered_outcome"] += 1
                    elif outcome is None:
                        errors["unknown_outcome"] += 1
                    else:
                        mature.append(outcome)
            pending = pending_by_scope[(seat, issuer)]
            if pending:
                errors["missing_terminal"] += pending
            placed, total = mature.count("placed"), len(mature)
            obstructed = any(reason not in ("late", "unknown_outcome") for reason in errors)
            if obstructed:
                coverage = "CENSORED"
            elif state.get("no_admissions"):
                coverage = "NO_DATA"
                errors["no_placement_admissions_observed"] += 1
            elif total:
                coverage = "COVERED"
            elif errors["unknown_outcome"]:
                coverage = "INSUFFICIENT"
            else:
                coverage = "NO_OPPORTUNITY"
            reports.setdefault(seat, {})[issuer] = {
                "numerator": placed, "denominator": total, "eligible_paired": len(eligible),
                "coverage": coverage, "issues": dict(sorted(errors.items()))}
        return reports


def read_decision_log(path: pathlib.Path, skip: int) -> dict:
    g = {"uid": None, "map": "", "end": 0, "seats": {}, "bots": set(), "perf": collections.defaultdict(new_perf),
         "sink": new_perf(), "series_perf": collections.defaultdict(new_perf), "acc": collections.defaultdict(new_acc),
         "notes": set(), "path": path, "dlog": True}
    copies = False
    placements = PlacementReceipts()
    started_utc = None
    complete_decision_log = False
    for r in iter_jsonl(path):
        kind, mod, seat = r.get("kind"), r.get("module") or "", r.get("seat")
        t = r.get("t")
        if type(t) is not int or t < 0:
            raise ValueError(f"MISSING decision tick in {path}")
        if kind == "scorecard_receipt":
            if (mod, r.get("channel")) == PLACEMENT_RECEIPT_CHANNEL and type(seat) is int:
                seat_row = g["seats"].get(seat)
                if seat_row is not None and not seat_row.get("non_combatant"):
                    placements.add(r, g["uid"], started_utc)
            continue
        g["end"] = max(g["end"], t)
        if kind == "header":
            if g["uid"] is not None:
                raise ValueError(f"duplicate decision header in {path}")
            uid = r.get("game_uid")
            if not isinstance(uid, str) or not uid.strip() or uid.strip() != uid:
                raise ValueError(f"MISSING game_uid in {path}")
            g["uid"], g["map"] = uid, r.get("map_title") or ""
            started_utc = r.get("started_utc")
        elif kind == "seat" and isinstance(r.get("index"), int):
            g["seats"][r["index"]] = r
        elif kind == "end" and mod == "decision_log":
            complete_decision_log = r.get("queue_stats") is True and all(
                r.get(key) == 0 for key in ("refused_lines_total", "queue_dropped", "queue_failed"))
        elif kind == "final_state":
            copies = True
        elif kind == "slow_cap" and (r.get("overflow") or 0) > 0:
            g["notes"].add("SLOW_ROWS_CAPPED")
        if copies and kind in ("state", "series"):
            continue
        if kind == "tick" and mod == "decision_log":
            perf_exact(g["sink"], t, sum(r.get(k) or 0 for k in ("sink_tick_us", "serialization_us", "flush_us")), skip)
        elif not isinstance(seat, int):
            continue
        elif kind == "slow":
            perf_exact(g["perf"][(seat, strip_label(mod))], t, r.get("us"), skip)
        elif kind == "state" and mod == "modular_bot":
            if r.get("bot_module") not in (None, "summary"):
                g["bots"].add(seat)
                perf_window(g["perf"][(seat, strip_label(r["bot_module"]))], r, skip)
        elif kind == "series":
            g["bots"].add(seat)
            g["acc"][seat]["series"].append(r)
            perf_exact(g["series_perf"][seat], t, r.get("us"), skip)
        else:
            observe(g["acc"][seat], r, kind, mod, t)
    if g["uid"] is None:
        raise ValueError(f"MISSING game_uid in {path}")
    playable = [s for s in g["seats"].values() if not s.get("non_combatant")
                and s.get("name") not in ("Neutral", "Creeps", "Everyone")]
    g["team"] = len(playable) > 2
    g["placement_receipts"] = placements.reports()
    g["bots"].update(g["placement_receipts"])
    if not complete_decision_log:
        for issuers in g["placement_receipts"].values():
            for receipt in issuers.values():
                receipt["coverage"] = "CENSORED"
                receipt["issues"]["decision_log_unproven"] = 1
    return g


def economy_health_rows(logs: pathlib.Path):
    """Use each UID-matched game file once, then legacy rows for other UIDs."""
    from replay_health import read_jsonl

    base = logs / "economy"
    seen = set()
    if base.exists():
        if base.is_symlink() or not base.is_dir():
            raise ValueError("invalid economy evidence directory")
        for directory in sorted(base.iterdir()):
            if directory.is_symlink() or not directory.is_dir():
                raise ValueError("invalid per-game economy directory")
            path = directory / "cameo-ai-economy-health.jsonl"
            if path.is_symlink() or not path.is_file():
                raise ValueError("incomplete per-game economy evidence")
            rows, _ = read_jsonl(path)
            ids = {row.get("game_uid") for row in rows if isinstance(row, dict)}
            if not rows or len(ids) != 1 or any(not isinstance(row, dict) for row in rows):
                raise ValueError("malformed or mixed per-game economy evidence")
            uid = next(iter(ids))
            if not isinstance(uid, str) or not uid or uid != directory.name or uid in seen:
                raise ValueError("ambiguous or mismatched per-game economy UID")
            seen.add(uid)
            yield from rows
    for row in iter_jsonl(logs / "cameo-ai-economy-health.jsonl"):
        if row.get("game_uid") not in seen:
            yield row


def read_logs_dir(logs: pathlib.Path) -> dict:
    """The per-dir side streams, indexed by game uid (and seat key where they carry one)."""
    ext = {"matches": {}, "eng": collections.defaultdict(lambda: [0, 0]), "fields": {}, "passive": collections.defaultdict(list),
           "econ": collections.defaultdict(list), "learn": {}, "engdrop": [], "perf": collections.defaultdict(dict)}
    for r in iter_jsonl(logs / c.MATCH_LOG):
        player = r.get("player") or {}
        stats = r.get("stats") or {}
        names = str(stats.get("stats_timeline_fields") or "").split(",")
        timeline = [dict(zip(names, row)) for row in stats.get("stats_timeline") or [] if isinstance(row, list)]
        ext["matches"][(r.get("game_uid"), player.get("seat"))] = {
            "timeline": timeline, "end": r.get("duration_ticks") or 0, "map": r.get("map_title") or "",
            "bot": bool(player.get("bot_type")), "faction": player.get("faction")}
    for r in iter_jsonl(logs / c.ENGAGEMENT_LOG):
        if r.get("record") == "engagement" and not r.get("skirmish"):
            out = r.get("outcome") or {}
            e = ext["eng"][(r.get("game_uid"), r.get("seat"))]
            e[0] += out.get("enemy_killed_value") or 0
            e[1] += out.get("own_lost_value") or 0
    limit = 15 * TPM  # expansion_report.harvested_at(15): last snapshot at or before minute 15, game must reach it
    for r in iter_jsonl(logs / c.SITUATION_LOG):
        ex, tick = r.get("expansion"), r.get("tick")
        if not isinstance(ex, dict) or not isinstance(tick, int):
            continue
        f = ext["fields"].setdefault((r.get("game_uid"), r.get("seat")), {"last": -1, "at": -1, "value": None})
        f["last"] = max(f["last"], tick)
        if f["at"] <= tick <= limit:
            f["at"], f["value"] = tick, ex.get("fields_harvested", 0)
    for path in sorted(logs.glob("cameo-ai-botpassive-*.jsonl")):
        for r in iter_jsonl(path):
            if r.get("record") == "health":
                ext["passive"][(r.get("game_uid"), r.get("seat"))].append(r)
    for r in economy_health_rows(logs):
        ext["econ"][(r.get("game_uid"), r.get("player"))].append(r)
    for path in sorted(logs.glob("learn_all_exposure_*.jsonl")):
        for r in iter_jsonl(path):
            ext["learn"].setdefault(r.get("game_id"), {})[r.get("seat")] = r
    # ENGDROP segments plus, per segment, client index -> InternalName from the "AI (<n>): seat=<name> ..." lines (Fable
    # F3: index order is not seat order). Only seat lines between two ENGDROP lines of the same segment are kept; lines
    # between the last ENGDROP line of one game and the first of the next are ambiguous and dropped.
    segment, last_tick, pending, seg_names = None, None, [], []
    for line in iter_lines(logs / "debug.log", "AI ("):
        m = SEATLINE.search(line)
        if m:
            pending.append((int(m.group(1)), m.group(2)))
            continue
        m = ENGDROP.search(line)
        if not m:
            continue
        ci, a, b, scans, tries_a, tries_b, tick = (None if x is None else int(x) for x in m.groups())
        if segment is None or tick < last_tick:  # a new game restarts the world tick
            segment = {}
            ext["engdrop"].append(segment)
            seg_names.append(collections.defaultdict(set))
        else:
            for pci, name in pending:
                seg_names[-1][pci].add(name)
        pending = []
        last_tick = tick
        s = segment.setdefault(ci, {"ab": 0, "tries": None, "scans": 0, "last": 0})
        s["ab"], s["last"] = max(s["ab"], a + b), tick
        s["scans"] = max(s["scans"], scans)
        if tries_a is not None:  # older logs have no tries fields: "seen" then comes from the seat's own rows only
            s["tries"] = max(s["tries"] or 0, tries_a + tries_b)
    for seg, names in zip(ext["engdrop"], seg_names):
        for ci, s in seg.items():
            s["names"] = set(names.get(ci, ()))
    for line in iter_lines(logs / "perf.log", "scope=game"):
        m = PERFLINE.search(line)
        if m:
            ext["perf"][int(m.group(1))].setdefault(m.group(2), {})[strip_label(m.group(3))] = (float(m.group(4)), float(m.group(5)))
    return ext


def seat_name_map(g: dict, ext: dict) -> dict:
    """InternalName -> seat index by rank (lobby slot order), refused on a count or faction mismatch."""
    names = {n for (uid, n) in list(ext["passive"]) + list(ext["econ"]) if uid == g["uid"] and n}
    bots = sorted(g["bots"])
    if not names:
        return {}
    if len(names) != len(bots):
        g["notes"].add("SEAT_MAP_UNRESOLVED")
        return {}
    mapping = dict(zip(sorted(names, key=natural_key), bots))
    for name, seat in mapping.items():
        rows = ext["econ"].get((g["uid"], name))
        faction = (g["seats"].get(seat) or {}).get("faction")
        if rows and faction and rows[0].get("faction") not in (None, faction):
            g["notes"].add("SEAT_MAP_FACTION_MISMATCH")
            return {}
    return mapping


# ── metrics: (game, seat, acc, ext, params) -> raw value or None ────────────────────────────────────────────────────
def share(n, d):
    return n / d if d else None


def hours(g):
    return g["end"] / (60 * TPM) if g["end"] > 0 else None


def m_idle_queue_share_rich(x, p):
    rich = p.get("bank_min", 1000)
    timeline = x["match"].get("timeline") if x["match"] else None
    if timeline:
        rows = [r for r in timeline if (r.get("banked") or 0) >= rich]
        return share(sum(1 for r in rows if (r.get("idle_queues") or 0) > 0), len(rows))
    rows = [reason for bank, reason in x["acc"]["pick_rows"] if bank >= rich]
    return share(sum(1 for reason in rows if reason in ("none_affordable", "no_buildable")), len(rows))


def m_refused_share(x, p):
    picks = x["acc"]["picks"]
    refused = sum(n for k, n in picks.items() if k.startswith("refused_"))
    return share(refused, refused + picks.get("queued", 0))


def m_queue_idle_windows(x, p):
    rows = x["econ"]
    if not rows or economy_invariants is None:
        return None
    try:
        report = economy_invariants.analyze(rows, x["game"]["uid"], rows[0].get("player"))
    except Exception:  # noqa: BLE001 - a strict-evidence failure is "no data", never a crash
        return None
    if report.get("status") not in ("BLOCK", "OBSERVED_HEALTHY"):
        return None
    return sum(1 for f in report.get("findings", []) if f.get("code") == "BUILDING_QUEUE_IDLE")


def _banks(x):
    return [(r.get("t") or 0, (r.get("cash") or 0) + (r.get("resources") or 0)) for r in x["acc"]["series"] if "cash" in r]


def m_float_share(x, p):
    banks = _banks(x)
    return share(sum(1 for _, b in banks if b >= p.get("bank_min", 10000)), len(banks))


def m_power_deficit_share(x, p):
    rows = [r for r in x["acc"]["series"] if "power_provided" in r and "power_drained" in r]
    return share(sum(1 for r in rows if r["power_drained"] > r["power_provided"]), len(rows))


def m_income_rate_consistency(x, p):
    rates, prev = [], None
    for r in x["acc"]["series"]:
        t = r.get("t") or 0
        if prev is not None and t > prev and (r.get("harvesters") or 0) > 0 and "income_since_last" in r:
            rates.append(r["income_since_last"] / r["harvesters"] / ((t - prev) / TPM))
        prev = t
    med = c.median(rates)
    if len(rates) < 3 or not med or med <= 0:
        return None
    return sum(min(1.0, max(0.0, r / med)) for r in rates) / len(rates)


def m_under_limit_broke_share(x, p):
    banks = sorted(_banks(x))
    ticks = [t for t, _ in banks]
    broke = under = 0
    for t, tracked, limit in x["acc"]["harv"]:
        i = bisect.bisect_right(ticks, t) - 1
        if i < 0 or not isinstance(tracked, int) or not isinstance(limit, int) or banks[i][1] >= p.get("cash_max", 1000):
            continue
        broke += 1
        under += tracked < limit
    return share(under, broke)


def m_anomalies_per_hour(x, p):
    h = hours(x["game"])
    return x["acc"]["anomalies"] / h if h else None


def m_mcv_deploy_rate(x, p):
    produced = sorted((m["produced"], m["last"]) for m in x["acc"]["mcv"].values() if m["produced"] is not None)
    if produced and produced[0][0] <= p.get("start_mcv_max_tick", 750):
        produced = produced[1:]  # the pre-placed start MCV gets a produced row too (ExpansionPlanner DecisionLog.cs:265)
    end = x["game"]["end"] - p.get("grace_ticks", 600)
    return share(sum(1 for _, last in produced if last < end), len(produced))


def m_deploy_fail_per_mcv(x, p):
    mcvs = x["acc"]["mcv"].values()
    return share(sum(m["fails"] for m in mcvs), len(mcvs))


def m_crawl_success_share(x, p):
    crawl = x["acc"]["crawl"]
    done = {k: n for k, n in crawl.items() if k not in p.get("continuing", [])}
    return share(sum(n for k, n in done.items() if k in p.get("success", ["Found"])), sum(done.values()))


def m_fields_held_15min(x, p):
    f = x["ext"]["fields"].get((x["game"]["uid"], x["seat_key"]))
    return f["value"] if f and f["last"] >= 15 * TPM else None


def m_idle_combat_share(x, p):
    rows = [r for r in x["passive"] if (r.get("combat_units") or 0) > 0]
    return share(sum(r.get("idle_combat_units", 0) / r["combat_units"] for r in rows), len(rows))


def m_stuck_squads_per_hour(x, p):
    h, rows = hours(x["game"]), x["passive"]
    if not h or not rows:
        return None
    rises, prev = 0, 0
    for r in sorted(rows, key=lambda r: r.get("tick") or 0):
        now = r.get("stuck_squads") or 0
        rises += max(0, now - prev)
        prev = now
    return rises / h


def m_engagement_trade(x, p):
    killed, lost = x["ext"]["eng"].get((x["game"]["uid"], x["seat_key"]), (0, 0))
    if lost <= 0:
        return None if killed <= 0 else float(p.get("ratio_cap", 3.0))
    return min(killed / lost, float(p.get("ratio_cap", 3.0)))


def m_launches_first_15min(x, p):
    rows = x["acc"]["launch"]
    if not rows or x["game"]["end"] < 15 * TPM:
        return None
    return sum(n for t, n in rows if t <= 15 * TPM)


def engineer_view(x):
    """(attempts, seen). seen = the seat has any capture row of its own (every one names a target) or ENGDROP tries_A +
    tries_B > 0 (targets a drop trigger actually tried). Not scans: scans counts visits that ran the Trigger A scan
    (EngineerBotModule.cs:807-809), so it is > 0 in almost every game (Fable N3; departs from design line 79).
    A shared ENGDROP index (not mapped to seats) gives only game-level tries: they may mark "seen", but attempts then
    come from the seat's own capture rows alone, never from another bot's drops."""
    cap, eng = x["acc"]["capture"], x["engdrop"]
    own = cap.get("assigned", 0) + cap.get("sent", 0) + cap.get("handoff_queued", 0)
    attempts = own if eng.get("shared") else max(own, eng.get("ab", 0))
    seen = sum(cap.values()) > 0 or (eng.get("tries") or 0) > 0
    return attempts, seen


def m_capture_attempts(x, p):
    attempts, seen = engineer_view(x)
    return attempts if seen else None


def m_capture_success_share(x, p):
    cap = x["acc"]["capture"]
    return share(cap.get("ownership_changed", 0), cap.get("ownership_changed", 0) + cap.get("ended", 0))


def m_powers_used_share(x, p):
    fired = unused = 0
    run = {}  # power -> fired during the current ready run
    for _, what, payload in sorted(x["acc"]["power"], key=lambda e: (e[0], e[1] != "state")):
        if what == "fired":
            fired += 1
            if payload in run:
                run[payload] = True
            continue
        ready = {tok.split(":", 1)[0] for tok in str(payload).split() if ":ready" in tok}
        for name in [n for n in run if n not in ready]:
            unused += not run.pop(name)
        for name in ready:
            run.setdefault(name, False)
    unused += sum(1 for v in run.values() if not v)
    return share(fired, fired + unused)


def m_hold_admit_share(x, p):
    pending, holds, admits = set(), 0, 0
    for item, d in x["acc"]["army"]:
        if d == "building_hold":
            holds += 1
            pending.add(item)
        elif d == "building_admit" and item in pending:
            admits += 1
            pending.discard(item)
    return share(admits, holds)


def m_repair_started_share(x, p):
    rep = x["acc"]["repair"]
    return share(rep.get("repair_order", 0), rep.get("repair_order", 0) + rep.get("repair_hold", 0))


def m_exposure_present(x, p):
    rows = x["ext"]["learn"].get(x["game"]["uid"])
    if rows is None:
        return None  # no exposure file for this game (writer off): no data, not "absent"
    row = rows.get(f"seat_{x['seat']}")
    signals = {k.get("signal") for k in (row or {}).get("knobs") or [] if isinstance(k, dict)}
    return 1.0 if len(signals) > 1 else 0.0


METRICS = {name[2:]: fn for name, fn in globals().items() if name.startswith("m_") and callable(fn)}


# ── per bot per game raw values ─────────────────────────────────────────────────────────────────────────────────────
def perf_raw(p: dict | None, ticks_after: int, bot_total) -> dict:
    if not p or not p["n"]:
        return {}
    return {"max_ms_after_t10": None if p["max"] is None else p["max"] / 1000.0,
            "ge5ms_count_after_t10": p["ge5"], "slow_rows_per_10k_ticks": p["slow"] * 10000.0 / max(1, ticks_after),
            "us_total_share": share(p["total"], bot_total)}


def merge_perf(*ps: dict) -> dict:
    out = new_perf()
    for p in ps:
        for k in ("n", "ge5", "slow", "total"):
            out[k] += p[k]
        if p["max"] is not None:
            out["max"] = p["max"] if out["max"] is None else max(out["max"], p["max"])
    return out


def engdrop_for(g: dict, segment_of: dict, name_to_seat: dict) -> dict:
    """ENGDROP counters per seat. A client index is NOT in seat order (Fable F3: in the 12-12 6v6 AI 1 = Multi1 and
    AI 2 = Multi0), so each index goes to a seat through its own debug.log seat lines (index -> InternalName) and the
    InternalName -> seat map; never through the botpassive file-name suffix. One bot with one index needs no lookup.
    When any index has no single name, or the names do not cover every bot seat once (a shared host index,
    SPIKE-FRANS-01, or any other count), every seat gets only the game-level tries, marked shared: no A + B, so one
    bot's drops never count as another seat's attempts (Fable F2). Shared scans indicate uncertain coverage only."""
    seg = segment_of.get(g["uid"]) or {}
    bots = sorted(g["bots"])
    if seg and len(seg) == len(bots):
        if len(bots) == 1:
            return {bots[0]: next(iter(seg.values()))}
        by_seat = {}
        for s in seg.values():
            names = s.get("names") or set()
            seat = name_to_seat.get(next(iter(names))) if len(names) == 1 else None
            if seat is None or seat in by_seat:
                break
            by_seat[seat] = s
        else:
            if set(by_seat) == set(bots):
                return by_seat
    if seg:
        g["notes"].add("ENGDROP_SHARED_INDEX")
    tries = [s["tries"] for s in seg.values() if s.get("tries") is not None]
    game = {"ab": 0, "tries": max(tries) if tries else None, "shared": True,
            "scans": max((s.get("scans", 0) for s in seg.values()), default=0)}
    return {seat: game for seat in bots}


def bot_records(g: dict, ext: dict, cfg: dict, segment_of: dict) -> list[dict]:
    skip, mods = int(cfg.get("skip_ticks", 10)), cfg.get("modules", {})
    label_to_mod = {lab: name for name, m in mods.items() for lab in (m.get("labels") or [])}
    name_to_seat = seat_name_map(g, ext) if g["dlog"] else {}
    names = {seat: name for name, seat in name_to_seat.items()}
    eng = engdrop_for(g, segment_of, name_to_seat)
    ticks_after = max(1, g["end"] - skip)
    out = []
    for seat in sorted(g["bots"]):
        if g["dlog"]:
            labels = {lab for (s, lab) in g["perf"] if s == seat}
        else:  # NO_DECISION_LOG: perf.log rows, already keyed by module (or by an unmapped label)
            labels = set(g["perf_log"].get(seat, {}))
        bot_total = sum(g["perf"][(seat, lab)]["total"] for lab in labels) if g["dlog"] else None
        rec = {"game": g["uid"], "seat": seat, "team": g["team"], "dlog": g["dlog"], "modules": {}}
        x = {"game": g, "seat": seat, "seat_key": f"seat_{seat + 1}", "acc": g["acc"][seat], "ext": ext,
             "match": ext["matches"].get((g["uid"], f"seat_{seat + 1}")), "passive": ext["passive"].get((g["uid"], names.get(seat)), []),
             "econ": ext["econ"].get((g["uid"], names.get(seat)), []), "engdrop": eng.get(seat, {"ab": 0, "tries": None})}
        for name in list(mods) + sorted(lab for lab in labels if lab not in label_to_mod and lab not in mods):
            mcfg, flags = mods.get(name, {}), []
            if not g["dlog"]:
                raw = dict(g["perf_log"].get(seat, {}).get(name, {}))
                flags = ["NO_DECISION_LOG"] + (["PERF_LOG_T0_10_INCLUDED"] if raw else [])
            else:
                if mcfg.get("perf_source") == "decision_log":
                    raw = perf_raw(merge_perf(g["sink"], g["series_perf"][seat]), ticks_after, None)
                else:
                    labs = mcfg.get("labels") or ([] if name in mods else [name])
                    ps = [g["perf"][(seat, lab)] for lab in labs if (seat, lab) in g["perf"]]
                    raw = perf_raw(merge_perf(*ps) if ps else None, ticks_after, bot_total)
                for metric, mc in (mcfg.get("metrics") or {}).items():
                    fn = METRICS.get(metric)  # a metric with no extractor (no source on master) is "no data"
                    try:
                        raw[metric] = fn(x, mc if isinstance(mc, dict) else {}) if fn else None
                    except (TypeError, ValueError, KeyError, AttributeError, ZeroDivisionError):
                        raw[metric] = None  # a malformed source row is "no data", never a crash
                if mcfg.get("floor") == "zero_activity":
                    attempts, seen = engineer_view(x)
                    if seen and attempts == 0:
                        flags.append("ZERO_ACTIVITY")
                    elif not seen and (x["engdrop"].get("scans") or 0) > 0:
                        flags.append("ENGINEER_TARGETS_UNOBSERVED")
            rec["modules"][name] = {"raw": raw, "flags": flags}
            if name == "base_builder" and (receipts := g.get("placement_receipts", {}).get(seat)):
                rec["modules"][name]["placement_receipts"] = receipts
        out.append(rec)
    return out


# ── scoring ─────────────────────────────────────────────────────────────────────────────────────────────────────────
def sub_score(v, band) -> float | None:
    if v is None or not isinstance(band, list) or len(band) != 2:
        return None
    bad, good = float(band[0]), float(band[1])
    if good == bad:
        return 100.0 if (v >= good) else 0.0
    return max(0.0, min(100.0, 100.0 * (float(v) - bad) / (good - bad)))


def weighted(metrics: dict, raw: dict, team: bool):
    """(score or None, partial, {metric: s}) over the metrics with data; w 0 metrics are shown, never scored."""
    subs, num, have, total = {}, 0.0, 0.0, 0.0
    for name, mc in (metrics or {}).items():
        if not isinstance(mc, dict):
            continue
        band = mc.get("band_team") if team and "band_team" in mc else mc.get("band")
        s = sub_score(raw.get(name), band)
        subs[name] = s
        w = float(mc.get("w", 1) or 0)
        total += w
        if s is not None and w > 0:
            num += w * s
            have += w
    if have <= 0:
        return None, False, subs
    return num / have, have < 0.5 * total, subs


def verified_placement_outcomes(records: list[dict], cfg: dict) -> None:
    """Attach the verified placement outcome band; leave headline ranking for verified timing coverage."""
    band = cfg.get("receipt_outcomes", {}).get("base_builder", {}).get("placement_band")
    for record in records:
        module = record["modules"].get("base_builder", {})
        scopes = module.get("placement_receipts")
        if not scopes:
            continue
        placed = sum(receipt["numerator"] for receipt in scopes.values())
        mature = sum(receipt["denominator"] for receipt in scopes.values())
        coverage = {receipt["coverage"] for receipt in scopes.values()}
        censored = "CENSORED" in coverage
        value = placed / mature if mature and not censored else None
        score = sub_score(value, band)
        if censored:
            note = "CENSORED"
        elif mature:
            note = "PERF_COVERAGE_UNAVAILABLE" if score is not None else "NO_BASELINE"
        else:
            note = next((state for state in ("INSUFFICIENT", "NO_DATA") if state in coverage), "NO_OPPORTUNITY")
        module["placement_outcome"] = {"numerator": placed, "denominator": mature, "rate": value,
                                       "score": score, "note": note}


def score_module(mcfg: dict, perf_cfg: dict, entry: dict, team: bool) -> dict:
    raw, flags = entry.get("raw") or {}, list(entry.get("flags") or [])
    s_out, out_partial, out_subs = weighted(mcfg.get("metrics") or {}, raw, team)
    s_perf, perf_partial, perf_subs = weighted(perf_cfg, raw, team)
    placement = entry.get("placement_outcome")
    if placement is not None:
        s_out, out_note = placement["score"], placement["note"]
        out_subs = {"placement_rate": s_out}
    elif "NO_DECISION_LOG" in flags:
        s_out, out_note = None, "NO_DECISION_LOG"
    elif "ENGINEER_TARGETS_UNOBSERVED" in flags:
        s_out, out_note = None, "NO_DATA"
    elif "ZERO_ACTIVITY" in flags and mcfg.get("floor") == "zero_activity":
        s_out, out_note = 0.0, "ZERO_ACTIVITY"
    else:
        out_note = NA if s_out is None else ("partial" if out_partial else "")
    both = [s for s in (s_out, s_perf) if s is not None]
    headline = min(both) if both and placement is None and out_note not in ("NO_DATA", "NO_DECISION_LOG") else None
    return {"S": headline, "S_out": s_out, "S_perf": s_perf, "out_note": out_note,
            "perf_partial": perf_partial, "subs": {**out_subs, **perf_subs}, "flags": flags}


def score_records(records: list[dict], cfg: dict) -> list[dict]:
    mods, perf_cfg = cfg.get("modules", {}), cfg.get("perf", {})
    for rec in records:
        rec["scores"] = {name: score_module(mods.get(name, {}), perf_cfg, entry, rec.get("team", False))
                         for name, entry in rec["modules"].items()}
    return records


def mad(values: list[float]) -> float | None:
    med = c.median(values)
    return None if med is None else c.median([abs(v - med) for v in values])


def aggregate(records: list[dict]) -> dict:
    """Per module: medians of S / S_out / S_perf, MAD of S, n samples, n games, and median sub-scores."""
    out = {}
    names = sorted({n for r in records for n in r["scores"]})
    for name in names:
        rows = [(r["game"], r["scores"][name]) for r in records if name in r["scores"]]
        values = [s["S"] for _, s in rows if s["S"] is not None]
        subs = collections.defaultdict(list)
        notes = collections.Counter()
        for _, s in rows:
            for k, v in s["subs"].items():
                if v is not None:
                    subs[k].append(v)
            notes.update(s["flags"] + ([s["out_note"]] if s["out_note"] else []) + (["perf_partial"] if s["perf_partial"] else []))
        out[name] = {"S": c.median(values), "S_out": c.median([s["S_out"] for _, s in rows]),
                     "S_perf": c.median([s["S_perf"] for _, s in rows]), "mad": mad(values), "n": len(values),
                     "n_games": len({g for g, s in rows if s["S"] is not None}),
                     "subs": {k: c.median(v) for k, v in subs.items()}, "notes": dict(notes)}
    return out


def compare(new: dict, base: dict | None) -> tuple[str, list[str]]:
    """Design section 4: the flag of one module plus the 3 sub-metrics that moved most."""
    if new.get("S") is None:
        return "NO_DATA", []
    if not base or base.get("S") is None:
        return "NO_BASELINE", []
    movers = sorted(((new["subs"][k] - v, k) for k, v in (base.get("subs") or {}).items()
                     if v is not None and new["subs"].get(k) is not None), key=lambda m: -abs(m[0]))
    top = [f"{k} {d:+.0f}" for d, k in movers[:3] if abs(d) > 0]
    if (base.get("n_games") or 0) < 3:
        return "BASELINE_THIN", top
    delta, threshold = new["S"] - base["S"], max(10.0, 3.0 * (base.get("mad") or 0.0))
    if delta < -threshold:
        return ("SEVERE" if -delta >= 25 else "REGRESSION"), top
    return ("IMPROVED" if delta >= threshold else "SAME"), top


# ── baselines ───────────────────────────────────────────────────────────────────────────────────────────────────────
def no_dlog_record(r: dict) -> bool:
    """A bot-game scored without a decision log (perf.log only)."""
    return r.get("dlog") is False or any("NO_DECISION_LOG" in (m.get("flags") or []) for m in (r.get("modules") or {}).values())


def baseline_payload(tag: str, records: list[dict], agg: dict, cfg: dict, sha: str) -> dict:
    """Baselines come only from games with the decision log on: a NO_DECISION_LOG record is never stored (Fable F1)."""
    kept = [r for r in records if not no_dlog_record(r)]
    if len(kept) != len(records):
        records, agg = kept, aggregate(kept)
    return {"map_tag": tag, "git_sha": sha, "date": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
            "config_hash": config_hash(cfg), "modules": agg,
            "games": [{"game": r["game"], "seat": r["seat"], "team": r["team"], "modules": r["modules"]} for r in records]}


def load_baseline(path: pathlib.Path, cfg: dict) -> tuple[dict | None, str]:
    """The baseline aggregate; re-scored from its stored raw values when the config hash differs."""
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None, "none"
    if data.get("config_hash") == config_hash(cfg):
        return data.get("modules") or {}, f"{path.name} sha={data.get('git_sha')}"
    games = [dict(g) for g in data.get("games") or []]
    # Baseline modules may contain a score computed with the previous placement band.
    # This file alone cannot prove the original receipt manifest. Keep a null placement
    # marker so score_module cannot silently substitute the ordinary base-builder band.
    withheld = False
    for game in games:
        builder = game.get("modules", {}).get("base_builder", {})
        if "placement_outcome" in builder or builder.get("placement_receipts"):
            builder["placement_outcome"] = {"score": None, "note": "PLACEMENT_REVERIFY_REQUIRED"}
            withheld = True
    detail = ", placement withheld pending receipt verification" if withheld else ""
    return aggregate(score_records(games, cfg)), f"{path.name} sha={data.get('git_sha')} (re-scored: config changed{detail})"


def write_baseline(path: pathlib.Path, payload: dict):
    """Writes atomically; an existing baseline is kept under a dated successor name, never overwritten in place."""
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.exists():
        stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
        os.replace(path, path.with_name(f"{path.stem}.prev-{stamp}.json"))
    tmp = path.with_name(path.name + ".tmp")
    tmp.write_text(json.dumps(payload, indent=1, sort_keys=True) + "\n", encoding="utf-8")
    os.replace(tmp, path)


# ── driver ──────────────────────────────────────────────────────────────────────────────────────────────────────────
def map_tag_of(title: str) -> str:
    return re.sub(r"[^A-Za-z0-9]+", "_", title or "unknown").strip("_") or "unknown"


def no_dlog_games(ext: dict, known: set, label_to_mod: dict) -> list[dict]:
    """Games with a matches record but no decision log: perf only, from the perf.log block whose tick is the game end
    (max_ms there covers the whole game, ticks 0-10 included; ge5ms and slow rows have no source there)."""
    games = {}
    for (uid, seat_key), m in ext["matches"].items():
        if uid in known or not m["bot"] or not str(seat_key).startswith("seat_"):
            continue
        g = games.setdefault(uid, {"uid": uid, "map": m["map"], "end": m["end"], "bots": set(), "dlog": False, "team": False,
                                   "notes": {"NO_DECISION_LOG"}, "perf_log": {}, "perf": {}, "seats": {},
                                   "acc": collections.defaultdict(new_acc)})
        g["bots"].add(int(str(seat_key)[5:]) - 1)
    for g in games.values():
        block = next((b for t, b in ext["perf"].items() if abs(t - g["end"]) <= 5), {})
        bots = sorted(g["bots"])
        if not block or len(block) != len(bots):
            continue
        for name, seat in zip(sorted(block, key=natural_key), bots):
            total = sum(tm for tm, _ in block[name].values())
            by_mod = g["perf_log"][seat] = {}
            for lab, (tm, mx) in block[name].items():
                e = by_mod.setdefault(label_to_mod.get(lab, lab), {"max_ms_after_t10": 0.0, "us_total_share": 0.0})
                e["max_ms_after_t10"] = max(e["max_ms_after_t10"], mx)
                e["us_total_share"] += share(tm, total) or 0.0
    return list(games.values())


def collect(dirs: list[pathlib.Path], cfg: dict, include_no_dlog: bool = False, *,
            strict_decisions: bool = False) -> tuple[list[dict], list[dict]]:
    """Games with a decision log; matches-only (NO_DECISION_LOG) games too only when include_no_dlog is set (Fable F1:
    cameo-ai-matches.jsonl is cumulative, so by default they would be every old game of the folder)."""
    skip = int(cfg.get("skip_ticks", 10))
    games, records, seen = [], [], set()
    label_to_mod = {lab: name for name, m in cfg.get("modules", {}).items() for lab in (m.get("labels") or [])}
    for logs in dict.fromkeys(c.logs_dir(d) for d in dirs):
        ext = read_logs_dir(logs)
        # The DEV sink names its file by a GUID, so game order is the file's last write (the game end).
        files = sorted(logs.glob("cameo-bot-decision-*.jsonl"), key=lambda f: (f.stat().st_mtime, f.name))
        dir_games = []
        skipped = False
        for path in files:
            try:
                game = read_decision_log(path, skip)
            except ValueError as error:
                if strict_decisions:
                    raise
                print(f"skipping invalid decision log {path}: {error}", file=sys.stderr)
                skipped = True
                continue
            if game["uid"] not in seen:
                dir_games.append(game)
        segment_of = {}
        # Skipping even one file invalidates the positional debug-log join.
        if not skipped and len(ext["engdrop"]) == len(dir_games):
            for g, seg in zip(dir_games, ext["engdrop"]):
                if all(s["last"] <= g["end"] + 50 for s in seg.values()):
                    segment_of[g["uid"]] = seg
        elif ext["engdrop"]:
            for g in dir_games:
                g["notes"].add("ENGDROP_UNATTRIBUTED")
        extra = no_dlog_games(ext, seen | {g["uid"] for g in dir_games}, label_to_mod) if include_no_dlog else []
        for g in dir_games + extra:
            seen.add(g["uid"])
            games.append(g)
            records += bot_records(g, ext, cfg, segment_of)
    return games, records


def fmt_s(v) -> str:
    return "-" if v is None else f"{v:.0f}"


def render(report: dict) -> str:
    lines = [f"# BOT MODULE SCORECARD  config {report['config_hash']}", ""]
    for tag, m in report["maps"].items():
        lines += [f"## {tag}  games {len(m['games'])}, bot-games {m['bot_games']}, baseline: {m['baseline']}", "",
                  "| module | S | S_out | S_perf | MAD | n | flag | top movers | notes |", "|---|---|---|---|---|---|---|---|---|"]
        for name, a in m["modules"].items():
            s_out = fmt_s(a["S_out"]) if a["S_out"] is not None else (
                "NO_DECISION_LOG" if "NO_DECISION_LOG" in a["notes"] else NA)
            notes = ", ".join(f"{k} x{v}" for k, v in sorted(a["notes"].items()) if k != NA)
            lines.append(f"| {name} | {fmt_s(a['S'])} | {s_out} | {fmt_s(a['S_perf'])} | {fmt_s(a['mad'])} | {a['n']} | "
                         f"{a['flag']} | {'; '.join(a['movers']) or '-'} | {notes or '-'} |")
        for record in m["records"]:
            placement = record["modules"].get("base_builder", {}).get("placement_outcome")
            if placement is not None:
                lines.append(f"- Placement {record['game']} seat {record['seat']}: "
                             f"{placement['numerator']}/{placement['denominator']} mature intents; "
                             f"outcome {fmt_s(placement['score'])}; {placement['note']}")
        for uid, notes in m["game_notes"].items():
            lines.append(f"- game {uid}: {', '.join(sorted(notes))}")
        lines.append("")
    return "\n".join(lines)


def verify_receipt_manifest(dirs: list[pathlib.Path], manifest: pathlib.Path) -> str:
    """Verify scorecard inputs and pin each directory's offline truth stream without scoring its labels."""
    root = manifest.resolve().parent
    blob = manifest.read_bytes()
    declared = {}
    for number, line in enumerate(blob.decode("utf-8-sig").splitlines(), 1):
        if not line.strip():
            continue
        match = re.fullmatch(r"([0-9a-fA-F]{64}) [ *](.+)", line)
        if not match:
            raise ValueError(f"invalid manifest line {number}")
        digest, name = match.groups()
        relative = pathlib.PurePosixPath(name.replace(chr(92), "/"))
        if relative.is_absolute() or ".." in relative.parts or ":" in relative.as_posix():
            raise ValueError(f"invalid evidence path on manifest line {number}")
        path = (root / relative).resolve()
        if not path.is_relative_to(root) or path in declared:
            raise ValueError(f"outside-root or duplicate evidence path on manifest line {number}")
        declared[path] = digest.lower()

    fixed_names = (c.MATCH_LOG, c.ENGAGEMENT_LOG, c.SITUATION_LOG, "cameo-ai-economy-health.jsonl", "debug.log", "perf.log")
    truth_pattern = "cameo-ai-truth-*.jsonl"
    patterns = ("cameo-bot-decision-*.jsonl", "cameo-ai-botpassive-*.jsonl", "learn_all_exposure_*.jsonl",
                truth_pattern)
    seen_uids = set()
    sources = set()
    for logs in dict.fromkeys(c.logs_dir(d).resolve() for d in dirs):
        if not logs.is_dir() or not logs.is_relative_to(root):
            raise ValueError(f"evidence directory is missing or outside manifest root: {logs}")
        present = {logs / name for name in fixed_names if (logs / name).is_file()}
        for pattern in patterns:
            present.update(logs.glob(pattern))
        present.update((logs / "economy").glob("*/cameo-ai-economy-health.jsonl"))
        expected = {path for path in declared if path.parent == logs
                    and (path.name in fixed_names or any(path.match(pattern) for pattern in patterns))}
        expected.update(path for path in declared if path.parent.parent.parent == logs
                        and path.parent.parent.name == "economy"
                        and path.name == "cameo-ai-economy-health.jsonl")
        missing = expected - {path.resolve() for path in present}
        if missing:
            raise ValueError(f"declared scorecard input is missing: {min(missing)}")
        # Frozen evidence needs nonempty local truth for each actual game.
        truth = [path for path in present if path.match(truth_pattern)]
        if not truth or any(path.is_symlink() or not path.is_file() or path.stat().st_size == 0 for path in truth):
            raise ValueError(f"MISSING truth stream or invalid truth file in {logs}")
        sources.update(present)
    if not sources:
        raise ValueError("no scorecard input files found under manifest root")

    for source in sorted(sources):
        path = source.resolve()
        if not path.is_relative_to(root) or path not in declared:
            raise ValueError(f"scorecard input absent from frozen manifest: {source}")
        with path.open("rb") as stream:
            checksum = hashlib.sha256()
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                checksum.update(chunk)
        if checksum.hexdigest() != declared[path]:
            raise ValueError(f"scorecard input hash mismatch: {source}")
    # Match only after verifying all bytes. The writer hashes the exact UTF-8 UID.
    truth_files = {(p.parent, p.name) for p in sources if p.match(truth_pattern)}
    for path in sorted(sources):
        if not path.match("cameo-bot-decision-*.jsonl"):
            continue
        uid = None
        for row in iter_jsonl(path):
            if row.get("kind") != "header":
                continue
            if uid is not None:
                raise ValueError(f"duplicate decision header in {path}")
            uid = row.get("game_uid")
            if not isinstance(uid, str) or not uid.strip() or uid.strip() != uid:
                raise ValueError(f"MISSING game_uid in {path}")
        if uid is None:
            raise ValueError(f"MISSING game_uid in {path}")
        if uid in seen_uids:
            raise ValueError(f"duplicate game_uid in {path}")
        seen_uids.add(uid)
        key = hashlib.sha256(uid.encode("utf-8")).hexdigest()
        if (path.parent, f"cameo-ai-truth-{key}.jsonl") not in truth_files:
            raise ValueError(f"MISSING truth for decision game in {path}")
    return hashlib.sha256(blob).hexdigest()


def write_placement_csv(records: list[dict], manifest_hash: str, stream) -> None:
    writer = csv.writer(stream, lineterminator="\n")
    writer.writerow(("manifest_sha256", "game_uid", "seat", "module", "channel", "issuer", "numerator",
                     "denominator", "coverage", "placement_rate", "issues"))
    for record in sorted(records, key=lambda r: (r["game"], r["seat"])):
        module = record["modules"].get("base_builder", {})
        for issuer, receipt in sorted(module.get("placement_receipts", {}).items()):
            numerator, denominator = receipt["numerator"], receipt["denominator"]
            rate = numerator / denominator if receipt["coverage"] == "COVERED" and denominator else None
            writer.writerow((manifest_hash, record["game"], record["seat"], "base_builder", "placement", issuer,
                             numerator, denominator, receipt["coverage"], rate,
                             json.dumps(receipt["issues"], sort_keys=True, separators=(",", ":"))))


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("dirs", nargs="+", type=pathlib.Path, help="match dirs or Logs dirs (a file selects its Logs dir)")
    ap.add_argument("--map-tag", help="one tag for every game (default: the map title of each game)")
    ap.add_argument("--baseline", type=pathlib.Path, default=DEFAULT_BASELINES, help="baseline dir (<dir>/<map_tag>.json)")
    ap.add_argument("--write-baseline", action="store_true", help="write the baseline (only on a USER-qualified build)")
    ap.add_argument("--sha", default="unknown", help="git SHA of the scored build, stored in a written baseline")
    formats = ap.add_mutually_exclusive_group()
    formats.add_argument("--json", action="store_true")
    formats.add_argument("--receipt-csv", action="store_true", help="write raw placement receipt cohorts as CSV")
    ap.add_argument("--receipt-manifest", type=pathlib.Path, help="frozen input SHA256SUMS manifest")
    ap.add_argument("--config", type=pathlib.Path, default=DEFAULT_CONFIG)
    ap.add_argument("--include-no-dlog", action="store_true",
                    help="also score matches-only games (no decision log, perf only); they are never stored in a baseline")
    args = ap.parse_args(argv)

    if args.receipt_csv and (args.receipt_manifest is None or args.write_baseline):
        ap.error("--receipt-csv requires --receipt-manifest and cannot write baselines")

    cfg = load_config(args.config)
    manifest_hash = None
    if args.receipt_manifest is not None:
        try:
            manifest_hash = verify_receipt_manifest(args.dirs, args.receipt_manifest)
        except (OSError, ValueError) as error:
            ap.error(str(error))
    try:
        games, records = collect(args.dirs, cfg, args.include_no_dlog,
                                 strict_decisions=manifest_hash is not None or args.write_baseline)
    except ValueError as error:
        ap.error(str(error))
    if manifest_hash is not None:
        try:
            if verify_receipt_manifest(args.dirs, args.receipt_manifest) != manifest_hash:
                raise ValueError("frozen receipt manifest changed while being read")
        except (OSError, ValueError) as error:
            ap.error(str(error))
    if not records:
        print("no bot games found (no decision log" + ("" if args.include_no_dlog else "; --include-no-dlog adds matches-only games")
              + ")", file=sys.stderr)
        return 1
    if args.receipt_csv:
        write_placement_csv(records, manifest_hash, sys.stdout)
        return 0
    if manifest_hash is not None:
        verified_placement_outcomes(records, cfg)
    score_records(records, cfg)
    tag_of = {g["uid"]: args.map_tag or map_tag_of(g["map"]) for g in games}
    report = {"config_hash": config_hash(cfg), "maps": {}}
    if manifest_hash is not None:
        report["receipt_manifest_sha256"] = manifest_hash
    for tag in sorted(set(tag_of.values())):
        recs = [r for r in records if tag_of[r["game"]] == tag]
        agg = aggregate(recs)
        path = args.baseline / f"{tag}.json"
        written = False
        if args.write_baseline:
            base_recs = [r for r in recs if not no_dlog_record(r)]  # NO_DECISION_LOG never enters a baseline (F1)
            if base_recs:
                write_baseline(path, baseline_payload(tag, base_recs, aggregate(base_recs), cfg, args.sha))
                written, base_note = True, f"WRITTEN {path} ({len(base_recs)} bot-games with a decision log)"
            else:
                base_note = "NOT WRITTEN (no game with a decision log; NO_DECISION_LOG games are never stored)"
            base = None
        else:
            base, base_note = load_baseline(path, cfg)
        for name, a in agg.items():
            a["flag"], a["movers"] = (("BASELINE_WRITTEN" if written else "NO_BASELINE"), []) if args.write_baseline \
                else compare(a, (base or {}).get(name))
        report["maps"][tag] = {"games": sorted({r["game"] for r in recs}), "bot_games": len(recs), "baseline": base_note,
                               "modules": agg, "game_notes": {g["uid"]: sorted(g["notes"]) for g in games
                                                              if tag_of[g["uid"]] == tag and g["notes"]},
                               "records": [{k: r[k] for k in ("game", "seat", "team", "modules", "scores")} for r in recs]}
    if args.json:
        print(json.dumps(report, indent=1, sort_keys=True, default=sorted))
    else:
        print(render(report))
    return 0


if __name__ == "__main__":
    sys.exit(main())
