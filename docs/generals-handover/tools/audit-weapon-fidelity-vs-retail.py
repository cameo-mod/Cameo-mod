#!/usr/bin/env python3
"""Weapon fidelity audit: do the Generals weapons match retail Generals / Zero Hour? (queue item 10)

METHOD. Same as `audit-fidelity-vs-retail.py`, one level down. Each Generals actor that is joined to a
retail object at EXACT, STRONG or CURATED confidence contributes one pair: the Cameo weapon of its
first non-garrison armament, and the retail PRIMARY weapon of that object. Per pair the tool
compares:

  damage   Cameo `Damage` of the first damage warhead, against retail `primaryDamage`
  range    Cameo `Range` (1/1024 cell), against retail `attackRange` (world units)
  rate     shots per second: Cameo `Burst / (ReloadDelay + (Burst-1) * BurstDelays)` ticks, against
           retail `clipSize / ((clipSize-1) * delayBetweenShots + clipReloadTime)` ms (a clipless
           weapon is one shot per `delayBetweenShots`)
  speed    Cameo `Projectile: Speed`, against retail `weaponSpeed` (an instant weapon has none)
  radius   Cameo `Spread` of the damage warhead, against retail `primaryDamageRadius`

Units differ, so the tool takes the median of cameo / retail over all pairs as the mod's scale for that
field and flags a pair whose own ratio is off it by more than a tolerance. A field is "clean" when at
least 60% of its pairs sit within 15% of the median.

Each flagged cell is classified, with evidence: variant (the weapon name carries a qualifier such as
Garrison, AI, Upgraded, Nuclear; the weapon inherits another weapon and its value is the parent's; the
actor that uses it was itself classified a variant or drone by the unit audit; or the Cameo weapon is
shared by actors whose retail weapons differ) or unexplained. Where a weapon is defined matters for fixing:
only weapons in `ContentPacks/Generals/*/yaml/weapons.yaml` are ours; `weapons/generals.yaml` is
upstream's directory, so those cells are reported and never edited."""
from __future__ import annotations

import argparse
import glob
import importlib.util
import json
import math
import pathlib
import re
import statistics
import sys
from collections import Counter, defaultdict

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("fid", HERE / "audit-fidelity-vs-retail.py")
fid = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fid)

PROJECT, ARCH, miniyaml = fid.PROJECT, fid.ARCH, fid.miniyaml
OUT = PROJECT / "roster" / "data" / "fidelity-weapons-2026-11-12.txt"
TOL = {"damage": 0.50, "range": 0.20, "rate": 0.35, "speed": 0.40, "radius": 0.50}
QUALIFIER = re.compile(r"(garrison|_ai$|ai$|upgrad|nuclear|nuke|laser|emp|toxin|anthrax|beta|gamma|advanced|"
                       r"super|shockwave|veteran|elite|heroic|promotion|salvage|_up$)", re.I)


def own_weapon_files():
    """{weapon name: relative file} for weapons defined in our packs."""
    out = {}
    for f in glob.glob(str(fid.ARCH / "mods" / "cameo" / "ContentPacks" / "Generals" / "*" / "yaml" / "weapons.yaml")):
        for m in re.finditer(rb"(?m)^([A-Za-z0-9_^]+):[ \t]*\r?$", pathlib.Path(f).read_bytes()):
            out[m.group(1).decode()] = pathlib.Path(f)
    return out


def cameo_weapon(rs, name):
    wn = rs.resolve_weapon(name)
    if wn is None:
        return None
    dmg = rad = None
    for k in wn.children:
        if k.key.split("@")[0] == "Warhead" and k.value in ("SpreadDamage", "TargetDamage"):
            dmg, rad = fid.child_value(k, "Damage"), fid.child_value(k, "Spread")
            break
    reload_ = fid.child_value(wn, "ReloadDelay") or 1
    burst = fid.child_value(wn, "Burst") or 1
    bd = wn.child("BurstDelays")
    delay = fid.num(str(bd.value).split(",")[0]) if bd is not None and bd.value else 0
    rate = burst / (reload_ + (burst - 1) * (delay or 0)) if reload_ else None
    return {"damage": dmg, "radius": rad, "range": fid.child_value(wn, "Range"), "rate": rate,
            "speed": fid.child_value(wn, "Projectile", "Speed")}


def retail_weapon(w):
    delay, clip, clipr = w.get("delayBetweenShots"), w.get("clipSize") or 0, w.get("clipReloadTime") or 0
    rate = None
    if delay:
        rate = (1000.0 / delay) if clip <= 1 else clip / (((clip - 1) * delay + clipr) / 1000.0)
    sp = w.get("weaponSpeed")
    return {"damage": w.get("primaryDamage"), "radius": w.get("primaryDamageRadius"), "range": w.get("attackRange"),
            "rate": rate, "speed": sp if sp and sp < 1e5 else None}


def usable(f, cv, rv):
    if not cv or not rv or cv <= 0 or rv <= 0:
        return False
    if f == "damage":
        return cv > 1 and rv > 1
    if f == "range":
        return 5 < rv < 10000
    return True


def analyze(rs, unit_cells):
    retail = {}
    for rec in json.loads(fid.RETAIL.read_text(encoding="utf-8"))["objects"]:
        if rec["object"] not in retail or rec.get("game") == "zerohour":
            retail[rec["object"]] = rec
    rows = json.loads(fid.MAP.read_text(encoding="utf-8"))["actors"]
    actor_kind = {}
    for c in unit_cells:
        if c["kind"] in ("variant", "drone"):
            actor_kind.setdefault(c["actor"], (c["kind"], c["evidence"]))
    pairs = defaultdict(list)           # cameo weapon -> [(actor, retail weapon name, retail stats)]
    for r in rows:
        a, obj = r["actor"], r.get("object")
        if r.get("confidence") not in fid.CONFIDENT or not obj or fid.SKIP.search(a) or obj not in retail:
            continue
        n = rs.resolve(a)
        rw = (retail[obj].get("weaponPrimaryResolved") or {})
        if n is None or not rw:
            continue
        for c in n.children:
            if c.key.split("@")[0] == "Armament" and "GARRISON" not in c.key.upper() and c.child("Weapon") is not None:
                pairs[c.child("Weapon").value.strip()].append((a, rw.get("name"), retail_weapon(rw)))
                break
    weapons = {}
    for wname, lst in pairs.items():
        cw = cameo_weapon(rs, wname)
        if cw:
            weapons[wname] = (cw, lst)

    ratios = defaultdict(list)
    for wname, (cw, lst) in weapons.items():
        rw = lst[0][2]
        for f in TOL:
            if usable(f, cw[f], rw[f]):
                ratios[f].append(cw[f] / rw[f])
    median = {f: statistics.median(v) for f, v in ratios.items() if len(v) >= 5}
    clean = {f: sum(1 for x in ratios[f] if abs(x / median[f] - 1) <= 0.15) / len(ratios[f]) >= 0.60 for f in median}

    ours = own_weapon_files()
    cells = []
    for wname, (cw, lst) in weapons.items():
        distinct = {(rn, tuple(sorted((k, v) for k, v in rs_.items() if v is not None))) for _a, rn, rs_ in lst}
        for f, tol in TOL.items():
            rw = lst[0][2]
            m = median.get(f)
            if not m or not usable(f, cw[f], rw[f]):
                continue
            ratio = (cw[f] / rw[f]) / m
            if abs(ratio - 1) <= tol:
                continue
            node = rs.weapon(wname)
            parent = next((p for _k, p in rs.inherits_of(node)), None) if node is not None else None
            pw = cameo_weapon(rs, parent) if parent and not parent.startswith("^") else None
            if QUALIFIER.search(wname):
                kind, why = "variant", "weapon name '%s' carries a variant qualifier" % wname
            elif pw and pw.get(f) == cw[f]:
                kind, why = "variant", "same %s as its parent weapon %s" % (f, parent)
            elif len({d[0] for d in distinct}) > 1:
                kind, why = "variant", "shared by actors whose retail weapons differ (%s)" % ", ".join(sorted({d[0] for d in distinct})[:3])
            elif any(a in actor_kind for a, _rn, _rs in lst):
                a = next(a for a, _rn, _rs in lst if a in actor_kind)
                kind, why = "variant", "used by %s, a %s in the unit audit" % (a, actor_kind[a][0])
            else:
                kind, why = "unexplained", "the retail weapon of the same unit, and the value differs"
            where = "ours" if wname in ours else "outside (weapons/generals.yaml or upstream)"
            cells.append({"score": abs(math.log(ratio)), "weapon": wname, "retail": lst[0][1], "field": f, "cameo": cw[f],
                          "rv": rw[f], "ratio": ratio, "kind": kind, "evidence": why, "where": where,
                          "actors": [a for a, _rn, _rs in lst][:3],
                          "fixable": kind == "unexplained" and wname in ours and clean.get(f, False) and f in ("range",)})
    cells.sort(key=lambda c: (c["kind"] != "unexplained", -c["score"]))
    return {"weapons": weapons, "median": median, "clean": clean, "ratios": ratios, "cells": cells, "ours": ours}


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--print", action="store_true", dest="show")
    args = ap.parse_args()
    rs = miniyaml.Ruleset(ARCH)
    unit = fid.analyze(rs)["cells"]
    res = analyze(rs, unit)
    cells, median, clean, ratios = res["cells"], res["median"], res["clean"], res["ratios"]
    kinds = Counter(c["kind"] for c in cells)
    own_un = [c for c in cells if c["kind"] == "unexplained" and c["where"] == "ours"]
    lines = ["Weapon fidelity audit vs retail Generals / Zero Hour, 2026-11-12",
             "Generated by tools/audit-weapon-fidelity-vs-retail.py. Read its docstring for the method.", "",
             "%d Cameo weapons paired with a retail primary weapon; %d flagged cells: variant %d, unexplained %d (%d in our packs)."
             % (len(res["weapons"]), len(cells), kinds["variant"], kinds["unexplained"], len(own_un)), "",
             "Mod scale per field (median Cameo / retail):"]
    for f, m in sorted(median.items()):
        lines.append("  %-7s x%-10.4g (%d weapons, tolerance +/-%d%%, scale %s)" % (
            f, m, len(ratios[f]), int(TOL[f] * 100), "clean" if clean[f] else "loose"))
    lines += ["", "%-6s %-11s %-34s %-28s %-7s %10s %10s %6s  %-9s %s" % (
        "score", "class", "cameo weapon", "retail weapon", "field", "cameo", "retail", "ratio", "defined", "evidence")]
    for c in cells:
        lines.append("%-6.2f %-11s %-34s %-28s %-7s %10.4g %10.4g %6.2f  %-9s %s%s" % (
            c["score"], c["kind"], c["weapon"], str(c["retail"]), c["field"], c["cameo"], c["rv"], c["ratio"],
            c["where"].split(" ")[0], ("[used by %s] " % ",".join(c["actors"])), c["evidence"]))
    OUT.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("weapons %d; flagged %d: variant %d, unexplained %d (%d ours) -> %s" % (
        len(res["weapons"]), len(cells), kinds["variant"], kinds["unexplained"], len(own_un), OUT.relative_to(PROJECT)))
    for f, m in sorted(median.items()):
        print("  %-7s x%-9.4g %s" % (f, m, "clean" if clean[f] else "loose"))
    if args.show:
        print("\n".join(lines[:60]))
    return 0


if __name__ == "__main__":
    sys.exit(main())
