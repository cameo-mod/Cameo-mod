#!/usr/bin/env python3
"""Fidelity audit: do the Generals actors match retail Generals / Zero Hour?

WHY (queue items 8 and 9, 2026-11-12): the project's goal is a faithful recreation of retail. Costs,
health, speed and weapons were set actor by actor over months; nothing compared them to the retail
INI as a set, and every difference needs a reason.

METHOD. Retail is the extracted INI, normalized by `extract-retail-unit-stats.py`
(`Generals Conceptualization/roster/retail-unit-stats.json`). Each Cameo actor is joined to its retail
object through `roster/actor-model-map.json`, keeping only confidence EXACT, STRONG or CURATED
(a WEAK or NONE match is a guess; comparing a guess to retail produces noise). Cameo values are read
from the resolved actor and weapon (`tools/audit/miniyaml.py`).

THE UNITS DIFFER, so a raw comparison is meaningless: Cameo health is about 60x to 117x retail,
speed about 2.5x on the ground, range is in 1/1024 cells and retail in world units. The tool does
not assume the factors. For each (class, field) it takes the MEDIAN of cameo / retail over all joined
actors as the mod's convention, and flags an actor whose own ratio sits more than a tolerance away.

EVERY FLAGGED CELL IS CLASSIFIED, with its evidence:
  drone        a Cameo drone (the id says `drone`). Retail has only the Battle, Scout and Hellfire
               drones; the mod's drone family is its own, so a retail comparison does not apply.
  variant      a deliberate difference, one of: the Cameo tooltip carries a qualifier the retail name
               lacks (Advanced, Laser, Fortified...); the actor inherits a Generals actor that is
               itself mapped to the same retail object (a child of a base); or the map is a CURATED
               judgement between differently named things.
  unexplained  none of the above: the actor is the retail unit under its own name and its value
               differs. These are the candidates `fix-fidelity-outliers.py` may change.

A cell is FIXABLE only if it is unexplained, its (class, field) has a clean scale (at least 60% of the
class within 15% of the median) and the target is a round number on that scale: cost (x1),
vehicle health (x100), vehicle and infantry speed (x2.5). Range and damage, infantry and
structure health, and aircraft health are reported but never auto-fixed (their scales are loose).

SKIPPED, because the mod differs on purpose or the number is not one thing: ShockWave, bot, boss,
loaded-garrison and squad variants, mob members, husks, holes, promotions and "coming soon"
placeholders; and any actor with no retail match at EXACT/STRONG/CURATED confidence. Build time is not
compared: Cameo derives it from cost (`BuildDurationModifier`)."""
from __future__ import annotations

import argparse
import json
import math
import pathlib
import re
import statistics
import sys
from collections import Counter, defaultdict

HERE = pathlib.Path(__file__).resolve().parent
PROJECT = HERE.parent
ARCH = pathlib.Path(
    __import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>") +
    r"\Cameo-mod (archive)")
sys.path.insert(0, str(ARCH / "tools" / "audit"))
import miniyaml  # noqa: E402

RETAIL = PROJECT / "Generals Conceptualization" / "roster" / "retail-unit-stats.json"
MAP = PROJECT / "roster" / "actor-model-map.json"
OVERRIDES = PROJECT / "roster" / "actor-model-overrides.json"
OUT = PROJECT / "roster" / "data" / "fidelity-audit-2026-11-12.txt"

CONFIDENT = {"EXACT", "STRONG", "CURATED"}
SKIP = re.compile(r"(shockwave|_bot\b|boss|_e\d+$|squad|angrymob|_slave|_husk|hole|comingsoon|promotion|_destroyed)")
TOL = {"cost": 0.25, "hp": 0.30, "speed": 0.30, "range": 0.25, "damage": 0.50}
WEIGHT = {"cost": 1.0, "hp": 1.0, "speed": 1.0, "range": 1.0, "damage": 0.7}
# (class, field) -> multiplier applied to the retail value to get the target. Only clean scales.
FIX_SCALE = {("aircraft", "cost"): 1.0, ("infantry", "cost"): 1.0, ("vehicle", "cost"): 1.0,
             ("structure", "cost"): 1.0, ("vehicle", "hp"): 100.0,
             ("vehicle", "speed"): 2.5, ("infantry", "speed"): 2.5}


def num(text):
    """Cameo numeric: `4096`, `4c0` (4 cells), `c512` (half a cell)."""
    if text is None:
        return None
    t = str(text).strip()
    m = re.fullmatch(r"(\d*)c(\d+)", t)
    if m:
        return int(m.group(1) or 0) * 1024 + int(m.group(2))
    try:
        return float(t)
    except ValueError:
        return None


def child_value(node, *path):
    for p in path:
        node = node.child(p) if node is not None else None
    return num(node.value) if node is not None else None


def usable(field, cv, rv):
    """Both values must be positive and not a placeholder or an unbounded special case."""
    if not cv or not rv or cv <= 0 or rv <= 0:
        return False
    if field == "damage":
        return cv > 1 and rv > 1            # 1 and 1e-05 are placeholders for special weapons
    if field == "range":
        return 5 < rv < 10000               # suicide units (range 1) and superweapons (1e6)
    return True


def cameo_stats(rs, actor):
    n = rs.resolve(actor)
    if n is None:
        return None
    out = {"cost": child_value(n, "Valued", "Cost"), "hp": child_value(n, "Health", "HP") or child_value(n, "GeneralsHealth", "HP")}
    out["speed"] = child_value(n, "Mobile", "Speed") or child_value(n, "Aircraft", "Speed")
    out["range"] = out["damage"] = None
    for c in n.children:
        if c.key.split("@")[0] != "Armament" or "GARRISON" in c.key.upper():
            continue
        w = c.child("Weapon")
        if w is None or not w.value:
            continue
        wn = rs.resolve_weapon(w.value.strip())
        if wn is None:
            continue
        out["range"] = child_value(wn, "Range")
        for k in wn.children:
            if k.key.split("@")[0] == "Warhead" and k.value in ("SpreadDamage", "TargetDamage"):
                out["damage"] = child_value(k, "Damage")
                break
        break
    return out


def retail_stats(rec):
    w = rec.get("weaponPrimaryResolved") or {}
    loco = rec.get("locomotorResolved") or {}
    return {"cost": rec.get("buildCost"), "hp": rec.get("maxHealth"), "speed": loco.get("speed"),
            "range": w.get("attackRange"), "damage": w.get("primaryDamage")}


def norm(text) -> str:
    return re.sub(r"[^a-z0-9]", "", str(text or "").lower())


def tooltip(rs, actor) -> str:
    n = rs.resolve(actor)
    t = n.child("Tooltip") if n is not None else None
    nm = t.child("Name") if t is not None else None
    return (nm.value or "").strip() if nm is not None else ""


_LOG_LINES = None


def decision_line(actor: str) -> str:
    """A WORK_LOG line naming the actor together with a cost or price word, or ''."""
    global _LOG_LINES
    if _LOG_LINES is None:
        _LOG_LINES = (PROJECT / "WORK_LOG.md").read_text(encoding="utf-8", errors="ignore").splitlines()
    pat = re.compile(r"" + re.escape(actor) + r"")
    for ln in _LOG_LINES:
        if pat.search(ln) and re.search(r"(cost|price|priced)", ln, re.I) and re.search(r"decid|deliberate|on purpose", ln, re.I):
            return ln.strip()[:100]
    return ""


def classify(rs, actor, obj, rec, by_obj, notes, field=None):
    """(class, evidence) for a flagged actor."""
    if "drone" in actor:
        return "drone", "id says drone: a Cameo drone, no retail counterpart (retail has Battle, Scout and Hellfire drones only)"
    tt, rd = norm(tooltip(rs, actor)), norm(re.sub(r"^OBJECT:", "", rec.get("displayName") or ""))
    if rd and rd in tt and tt != rd:
        return "variant", "tooltip '%s' carries qualifier '%s' not in retail name '%s'" % (
            tooltip(rs, actor), tt.replace(rd, "") or tt, re.sub(r"^OBJECT:", "", rec.get("displayName") or ""))
    idb = actor.split("_", 1)[1] if "_" in actor else actor
    core = norm(re.sub(r"^(Boss_|[A-Za-z]+_)?(America|China|GLA)(Vehicle|Infantry|Tank|Jet|Aircraft|Building)?", "", obj))
    if core and core in idb and idb != core:
        return "variant", "id '%s' carries qualifier '%s' that the retail object '%s' lacks" % (
            actor, idb.replace(core, "") or idb, obj)
    node = rs.actor(actor)
    parents = [p for _k, p in rs.inherits_of(node)] if node is not None else []
    if field and node is not None:
        mine = cameo_stats(rs, actor)
        for par in parents:
            if par.startswith("^") or rs.actor(par) is None:
                continue
            theirs = cameo_stats(rs, par)
            if theirs and mine and mine.get(field) is not None and mine[field] == theirs.get(field):
                return "variant", "same %s as its parent %s: the value is the parent's, so the parent's own cell is the one to judge" % (field, par)
    same = [p for p in parents if p in by_obj.get(obj, ())]
    if same:
        return "variant", "inherits %s, which is mapped to the same retail object" % same[0]
    if field == "cost":
        line = decision_line(actor)
        if line:
            return "variant", "WORK_LOG records a cost/price note for this actor: " + line
    if actor in notes:
        return "variant", "curated map, not the same named unit: " + notes[actor][:90]
    if rd and tt and rd != tt and rd not in tt and tt not in rd:
        return "variant", "named differently from retail ('%s' vs '%s'), a curated judgement map" % (
            tooltip(rs, actor), re.sub(r"^OBJECT:", "", rec.get("displayName") or ""))
    return "unexplained", "the retail unit under its own name; the value differs and nothing in the mod explains it"


def analyze(rs):
    """Everything the report and the fix tool need."""
    retail = {}
    for rec in json.loads(RETAIL.read_text(encoding="utf-8"))["objects"]:
        if rec["object"] not in retail or rec.get("game") == "zerohour":
            retail[rec["object"]] = rec
    rows = json.loads(MAP.read_text(encoding="utf-8"))["actors"]
    notes = json.loads(OVERRIDES.read_text(encoding="utf-8")).get("_aliasNotes", {})

    joined, by_obj = [], defaultdict(set)
    for r in rows:
        a, obj = r["actor"], r.get("object")
        if r.get("confidence") not in CONFIDENT or not obj or SKIP.search(a):
            continue
        if obj not in retail or r.get("category") in (None, "icononly"):
            continue
        cs = cameo_stats(rs, a)
        if cs is None:
            continue
        joined.append((a, obj, r["category"], r["confidence"], cs, retail_stats(retail[obj])))
        by_obj[obj].add(a)

    ratios = defaultdict(list)
    for _a, _o, cat, _c, cs, rt in joined:
        for f in TOL:
            if usable(f, cs[f], rt[f]):
                ratios[(cat, f)].append(cs[f] / rt[f])
    median = {k: statistics.median(v) for k, v in ratios.items() if len(v) >= 5}
    tight = {k: sum(1 for x in v if abs(x / median[k] - 1) <= 0.15) / len(v) >= 0.60
             for k, v in ratios.items() if k in median}

    cells = []
    for a, obj, cat, conf, cs, rt in joined:
        for f, tol in TOL.items():
            m = median.get((cat, f))
            if not m or not usable(f, cs[f], rt[f]):
                continue
            ratio = (cs[f] / rt[f]) / m
            if abs(ratio - 1) <= tol:
                continue
            cls, why = classify(rs, a, obj, retail[obj], by_obj, notes, f)
            clean = f == "cost" or tight.get((cat, f), False)   # cost is x1.000 by definition: no conversion
            fixable = cls == "unexplained" and (cat, f) in FIX_SCALE and clean
            target = round(rt[f] * FIX_SCALE[(cat, f)]) if fixable else None
            cells.append({"score": abs(math.log(ratio)) * WEIGHT[f], "actor": a, "object": obj, "class": cat,
                          "field": f, "cameo": cs[f], "retail": rt[f], "ratio": ratio, "kind": cls,
                          "evidence": why, "fixable": fixable, "target": target})
    cells.sort(key=lambda c: (c["kind"] != "unexplained", -c["score"]))
    return {"joined": joined, "median": median, "tight": tight, "ratios": ratios, "cells": cells}


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--print", action="store_true", dest="show")
    args = ap.parse_args()

    res = analyze(miniyaml.Ruleset(ARCH))
    cells, median, tight, ratios = res["cells"], res["median"], res["tight"], res["ratios"]
    kinds = Counter(c["kind"] for c in cells)
    fixable = [c for c in cells if c["fixable"]]

    lines = ["Fidelity audit vs retail Generals / Zero Hour, 2026-11-12",
             "Generated by tools/audit-fidelity-vs-retail.py. Read its docstring for the method.", "",
             "%d actors joined to a retail object at EXACT/STRONG/CURATED confidence; %d flagged cells."
             % (len(res["joined"]), len(cells)),
             "Per class of cell: %s." % ", ".join("%s %d" % (k, kinds[k]) for k in ("drone", "variant", "unexplained")),
             "Of the %d unexplained, %d are FIXABLE (clean scale) and the rest are loose-scale fields reported only."
             % (kinds["unexplained"], len(fixable)), "",
             "Mod scale (median Cameo / retail), the convention each row is judged against:"]
    for (cat, f), m in sorted(median.items()):
        lines.append("  %-9s %-7s x%-8.3f (%d actors, tolerance +/-%d%%, scale %s)"
                     % (cat, f, m, len(ratios[(cat, f)]), int(TOL[f] * 100), "clean" if tight[(cat, f)] else "loose"))
    lines += ["", "ratio = this actor's Cameo/retail divided by the mod's median for its class; 1.00 = follows the convention.",
              "Unexplained first (FIX = the tool would set the target value), then by deviation. cameo and retail are raw values.", "",
              "%-6s %-11s %-32s %-28s %-9s %-6s %9s %9s %6s  %s" % ("score", "class", "actor", "retail object", "type", "field", "cameo", "retail", "ratio", "evidence")]
    for c in cells:
        tag = ("FIX -> %d; " % c["target"]) if c["fixable"] else ""
        lines.append("%-6.2f %-11s %-32s %-28s %-9s %-6s %9.4g %9.4g %6.2f  %s%s" % (
            c["score"], c["kind"], c["actor"], c["object"], c["class"], c["field"], c["cameo"], c["retail"],
            c["ratio"], tag, c["evidence"]))
    OUT.parent.mkdir(parents=True, exist_ok=True)
    OUT.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("joined %d actors; flagged %d cells: %s; fixable %d -> %s" % (
        len(res["joined"]), len(cells), ", ".join("%s %d" % (k, kinds[k]) for k in ("drone", "variant", "unexplained")),
        len(fixable), OUT.relative_to(PROJECT)))
    if args.show:
        print("\n".join(lines[:70]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
