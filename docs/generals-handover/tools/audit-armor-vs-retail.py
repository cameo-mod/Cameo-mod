#!/usr/bin/env python3
"""Armor and damage type audit: do our warhead `Versus` tables match retail `Armor.ini`? (queue item 17)

RETAIL. Every retail weapon has a `DamageType` (SMALL_ARMS, ARMOR_PIERCING, INFANTRY_MISSILE, JET_MISSILES,
FLAME ...). Every retail object has an armor (`HumanArmor`, `TankArmor`, `StructureArmor` ...), and the armor
lists a percentage for each damage type. Damage taken = weapon damage x that percentage.

CAMEO. A warhead's `Versus` lists a percentage for each armor TYPE of the target actor (`None`, `Light`,
`Medium`, `Heavy`, `Wood`, `Concrete` ...; unlisted types take 100). The mod uses 7 armor types where retail
has about 25 armors, so one Cameo type stands for several retail armors.

METHOD. For each pair (Cameo weapon, retail weapon) taken from the actors that are paired EXACT or STRONG with a
retail object, and for each target actor paired the same way, retail says `multiplier(target's retail armor,
weapon's damage type)` and Cameo says `Versus[target's Armor Type]`. The tool groups the results by
(damage type, Cameo armor type) and reports, per group, the retail percentages that sit behind that Cameo type
and the Cameo percentage the weapons actually apply.

A group is FIXABLE when (a) every retail armor behind the Cameo type has the same percentage for that damage
type, within 10 points (a single retail value exists), (b) Cameo differs from it by more than 25 points, and
(c) the weapon is defined in our own packs and its own warhead already lists that armor type under `Versus`
(a plain value replacement; weapons that inherit the table, or that live in upstream's `weapons/` files, are
reported only). `fix-armor-versus.py` applies those."""
from __future__ import annotations

import collections
import importlib.util
import json
import pathlib
import statistics
import sys

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("w", HERE / "audit-weapon-fidelity-vs-retail.py")
w = importlib.util.module_from_spec(spec)
spec.loader.exec_module(w)
fid = w.fid
PROJECT, ARCH = fid.PROJECT, fid.ARCH
OUT = PROJECT / "roster" / "data" / "fidelity-armor-2026-11-12.txt"


def versus_of(rs, wname):
    wn = rs.resolve_weapon(wname)
    if wn is None:
        return None
    for k in wn.children:
        if k.key.split("@")[0] == "Warhead" and k.value in ("SpreadDamage", "TargetDamage"):
            v = k.child("Versus")
            return {c.key: fid.num(c.value) for c in v.children} if v is not None else {}
    return None


def analyze(rs):
    retail = {r["object"]: r for r in json.loads(fid.RETAIL.read_text(encoding="utf-8"))["objects"]}
    solid = [x for x in json.loads(fid.MAP.read_text(encoding="utf-8"))["actors"]
             if x.get("confidence") in ("EXACT", "STRONG") and x.get("object") in retail and not fid.SKIP.search(x["actor"])]
    targets = []
    for x in solid:
        n = rs.resolve(x["actor"])
        ar = retail[x["object"]].get("armorResolved")
        a = n.child("Armor") if n is not None else None
        t = a.child("Type").value.strip() if a is not None and a.child("Type") is not None and a.child("Type").value else None
        if t and ar:
            targets.append((x["actor"], t, ar))
    ours = w.own_weapon_files()
    groups = collections.defaultdict(lambda: {"retail": [], "cameo": [], "weapons": set(), "ours": set()})
    seen = set()
    for x in solid:
        n = rs.resolve(x["actor"])
        rw = retail[x["object"]].get("weaponPrimaryResolved") or {}
        dt = rw.get("damageType")
        if n is None or not dt:
            continue
        for c in n.children:
            if c.key.split("@")[0] == "Armament" and "GARRISON" not in c.key.upper() and c.child("Weapon") is not None:
                wn = c.child("Weapon").value.strip()
                if (wn, dt) not in seen:
                    seen.add((wn, dt))
                    v = versus_of(rs, wn)
                    if v is not None:
                        for _ta, tt, ar in targets:
                            g = groups[(dt, tt)]
                            g["retail"].append(ar["multipliers"].get(dt, ar["defaultMultiplier"]) * 100)
                            g["cameo"].append(v.get(tt, 100))
                            g["weapons"].add(wn)
                            if wn in ours:
                                g["ours"].add(wn)
                break
    rows = []
    for (dt, tt), g in groups.items():
        rv = g["retail"]
        single = max(rv) - min(rv) <= 10
        r_mean, c_mean = statistics.mean(rv), statistics.mean(g["cameo"])
        rows.append({"damage_type": dt, "cameo_type": tt, "n": len(rv), "retail_min": min(rv), "retail_max": max(rv),
                     "retail": r_mean, "cameo": c_mean, "single": single, "weapons": sorted(g["weapons"]),
                     "ours": sorted(g["ours"]), "fixable_group": single and abs(c_mean - r_mean) > 25})
    rows.sort(key=lambda r: -abs(r["cameo"] - r["retail"]))
    return rows


def main() -> int:
    rs = w.miniyaml.Ruleset(ARCH)
    rows = analyze(rs)
    bad = [r for r in rows if abs(r["cameo"] - r["retail"]) > 25]
    lines = ["Armor and damage type audit vs retail Armor.ini, 2026-11-12",
             "Generated by tools/audit-armor-vs-retail.py. Read its docstring for the method.", "",
             "%d (damage type, Cameo armor type) groups; %d differ from retail by more than 25 points; %d of those have one retail value (fixable group)." % (
                 len(rows), len(bad), sum(1 for r in bad if r["fixable_group"])), "",
             "%-22s %-9s %4s %12s %8s %7s  %s" % ("damage type", "cameo type", "n", "retail range", "retail", "cameo", "fixable group / weapons")]
    for r in rows:
        lines.append("%-22s %-9s %4d %5.0f to %-5.0f %8.0f %7.0f  %s %s" % (
            r["damage_type"], r["cameo_type"], r["n"], r["retail_min"], r["retail_max"], r["retail"], r["cameo"],
            "FIX" if r["fixable_group"] else "-", ",".join(r["weapons"][:4])))
    OUT.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print(lines[3])
    print("->", OUT.relative_to(PROJECT))
    return 0


if __name__ == "__main__":
    sys.exit(main())
