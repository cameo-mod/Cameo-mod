#!/usr/bin/env python3
"""Set warhead `Versus` entries to retail armor percentages where retail gives one clear value.

SOURCE: `audit-armor-vs-retail.py`. A group is (retail damage type, Cameo armor type). The tool acts on a weapon
only when ALL of these hold:
  - the group's retail percentages (over every target actor that has that Cameo armor type) agree within 10
    points, so a single retail value exists;
  - the damage type is an ordinary damage type. The special ones (SUBDUAL_*, SNIPER, HAZARD_CLEANUP, KILL_PILOT,
    SURRENDER, AURORA_BOMB, STATUS, DEPLOY, UNRESISTABLE, MICROWAVE, LASER) stand for mechanics Cameo builds in a
    different way (disable conditions, drone repair, one-shot kills), so a percentage copied over would break them;
  - the weapon is paired with exactly one retail damage type (a weapon shared by actors whose retail weapons differ
    in damage type is ambiguous and left);
  - the weapon is defined in our own packs (`ContentPacks/Generals/*/yaml/weapons.yaml`);
  - the weapon's own first damage warhead already has a `Versus:` node of its own (a weapon that inherits its
    table from a parent is reported, not edited: the parent may serve other actors);
  - the weapon's value for that armor type (listed, or 100 if unlisted) is more than 25 points from retail.
The value is set to the retail mean rounded to 5. A listed entry is replaced, an unlisted one is added under
the weapon's own `Versus:`.

    py tools/fix-armor-versus.py --check
    py tools/fix-armor-versus.py --apply
    py tools/fix-armor-versus.py --verify"""
from __future__ import annotations

import argparse
import importlib.util
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("a", HERE / "audit-armor-vs-retail.py")
a = importlib.util.module_from_spec(spec)
spec.loader.exec_module(a)
SPECIAL = {"SUBDUAL_VEHICLE", "SUBDUAL_BUILDING", "SUBDUAL_MISSILE", "SNIPER", "HAZARD_CLEANUP", "KILL_PILOT",
           "SURRENDER", "AURORA_BOMB", "STATUS", "DEPLOY", "UNRESISTABLE", "MICROWAVE", "LASER"}
OUT = a.PROJECT / "roster" / "data" / "armor-versus-2026-11-12.txt"


def weapon_span(raw: bytes, name: str):
    m = re.search(rb"(?m)^" + re.escape(name.encode()) + rb":[ \t]*(\r?\n)", raw)
    if not m:
        return None
    nxt = re.search(rb"(?m)^\S", raw[m.end():])
    return m.end(), m.end() + (nxt.start() if nxt else len(raw) - m.end()), m.group(1)


def first_versus(raw: bytes, s: int, e: int):
    """Span of the children of the first damage warhead's own `Versus:` node, or None."""
    body = raw[s:e]
    wh = re.search(rb"(?m)^\tWarhead(?:@[^:\r\n]*)?: (?:SpreadDamage|TargetDamage)[ \t]*\r?\n", body)
    if not wh:
        return None
    rest = body[wh.end():]
    end_wh = re.search(rb"(?m)^\t\S", rest)
    wbody = rest[:end_wh.start()] if end_wh else rest
    v = re.search(rb"(?m)^\t\tVersus:[ \t]*\r?\n", wbody)
    if not v:
        return None
    kids = re.match(rb"(?:\t\t\t[^\r\n]*\r?\n)*", wbody[v.end():]).group(0)
    base = s + wh.end() + v.end()
    return base, base + len(kids), kids


def plan(rs):
    rows = a.analyze(rs)
    ours = a.w.own_weapon_files()
    types = {}
    for r in rows:
        for wn in r["weapons"]:
            types.setdefault(wn, set()).add(r["damage_type"])
    todo, skipped = [], []
    for r in rows:
        if r["damage_type"] in SPECIAL or not r["single"]:
            continue
        target = int(round(r["retail"] / 5.0)) * 5
        for wn in r["ours"]:
            if len(types[wn]) > 1 or not wn[0].isupper():   # paired with two retail damage types, or not a weapon name: ambiguous
                continue
            cur = (a.versus_of(rs, wn) or {}).get(r["cameo_type"], 100)
            if abs(cur - target) <= 25:
                continue
            path = ours[wn]
            raw = path.read_bytes()
            sp = weapon_span(raw, wn)
            fv = first_versus(raw, sp[0], sp[1]) if sp else None
            row = {"weapon": wn, "type": r["cameo_type"], "damage_type": r["damage_type"], "cur": cur, "target": target, "path": path}
            (todo if fv else skipped).append(row if fv else dict(row, why="no `Versus:` of its own on the first damage warhead (inherited)"))
    return todo, skipped


def apply_one(raw: bytes, row):
    s, e, nl = weapon_span(raw, row["weapon"])
    base, end, kids = first_versus(raw, s, e)
    m = re.search(rb"(?m)^(\t\t\t" + re.escape(row["type"].encode()) + rb": )[^\r\n]*(\r?\n)", kids)
    if m:
        new = kids[:m.start()] + m.group(1) + str(row["target"]).encode() + m.group(2) + kids[m.end():]
    else:
        new = kids + b"\t\t\t" + row["type"].encode() + b": " + str(row["target"]).encode() + nl
    return raw[:base] + new + raw[end:]


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    args = ap.parse_args()
    todo, skipped = plan(a.w.miniyaml.Ruleset(a.ARCH))
    lines = ["Armor Versus changes, 2026-11-12", "", "TO SET: %d" % len(todo),
             "%-30s %-10s %-18s %5s -> %s" % ("weapon", "armor type", "retail damage type", "now", "retail")]
    for r in todo:
        lines.append("%-30s %-10s %-18s %5d -> %d" % (r["weapon"], r["type"], r["damage_type"], r["cur"], r["target"]))
        print(lines[-1])
    lines += ["", "OWN WEAPONS LEFT ALONE: %d" % len(skipped)] + [
        "%-30s %-10s %-18s %5d -> %d  %s" % (r["weapon"], r["type"], r["damage_type"], r["cur"], r["target"], r["why"]) for r in skipped]
    if args.apply:
        for r in todo:
            r["path"].write_bytes(apply_one(r["path"].read_bytes(), r))
    if args.check:
        OUT.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("%d Versus entries to set, %d own-weapon cells left (inherited table)" % (len(todo), len(skipped)))
    if args.verify:
        return 1 if todo else 0
    return 0


if __name__ == "__main__":
    sys.exit(main())
