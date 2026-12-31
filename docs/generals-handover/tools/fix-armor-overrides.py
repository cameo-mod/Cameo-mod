#!/usr/bin/env python3
"""Write retail armor percentages into warhead `Versus` tables as MiniYaml override nodes.

DECISION do not edit upstream `weapons/generals.yaml`, do not add armor types. Use MiniYaml node merging: for a weapon defined upstream, write a block
with the same weapon name in OUR pack's `weapons.yaml`; the engine merges it into the upstream definition (later file wins, node by node), so
upstream's file stays untouched. A weapon defined in our own pack is edited in place.

WHAT TO WRITE. Retail: damage taken = weapon damage x `Armor.ini[armor][damage type]`. The mod has 7 armor types where retail has about 25 armors. The
target for (weapon W, type T) is that armor's percentage for W's retail damage type, rounded to 5.

WHICH WEAPONS. A weapon is paired with a retail damage type through the actors that fire it (their retail primary weapon).
It is acted on only if it is paired with ONE damage type, the damage type is an ordinary one (not SUBDUAL_*, SNIPER,
HAZARD_CLEANUP, KILL_PILOT, SURRENDER, STATUS, DEPLOY, UNRESISTABLE, MICROWAVE, LASER: those stand for mechanics Cameo
builds differently), and the weapon's CURRENT percentage (merged, as the engine sees it) differs from the target by more
than 15 points. Each damage warhead (`SpreadDamage`, `TargetDamage`) of the weapon gets the override; the warhead node
is named by its resolved key so it merges onto the existing warhead rather than adding one.

WHERE IT WRITES. Weapon defined in one of our `ContentPacks/Generals/*/yaml/weapons.yaml`: its block is edited in place (an
existing Versus line is replaced, a missing line or node is added). Weapon defined only upstream: a block is appended to
the weapons file of the faction named by the weapon's own prefix (USA, CH, GL; else the first actor that fires it), between the marker lines below, so a re-run finds it
(idempotent: the current merged value already equals the target). `check-armor-override-targets.py` (a verify-all gate)
confirms every appended block names a weapon that exists upstream and a warhead key that exists in it.

    py tools/fix-armor-overrides.py --check
    py tools/fix-armor-overrides.py --apply
    py tools/fix-armor-overrides.py --verify"""
from __future__ import annotations

import argparse
import collections
import importlib.util
import json
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent


def load(name, fn):
    s = importlib.util.spec_from_file_location(name, HERE / fn)
    m = importlib.util.module_from_spec(s)
    s.loader.exec_module(m)
    return m


arm = load("arm", "audit-armor-vs-retail.py")
fv = load("fv", "fix-armor-versus.py")
fid, w = arm.fid, arm.w
GEN = fid.ARCH / "mods" / "cameo" / "ContentPacks" / "Generals"
SPECIAL = {"SUBDUAL_VEHICLE", "SUBDUAL_BUILDING", "SUBDUAL_MISSILE", "SNIPER", "HAZARD_CLEANUP", "KILL_PILOT",
           "SURRENDER", "STATUS", "DEPLOY", "UNRESISTABLE", "MICROWAVE", "LASER"}
BEGIN = "# D33-ARMOR-OVERRIDES begin: retail Versus percentages for weapons defined upstream (tools/fix-armor-overrides.py)"
END = "# D33-ARMOR-OVERRIDES end"
OUT = fid.PROJECT / "roster" / "data" / "armor-overrides-2026-11-12.txt"
TOL = 15   # points; the first pass used 25 and left tank shells at 33 against retail 10 on infantry
FACTION_DIR = {"usa": "USA", "china": "China", "gla": "GLA"}


def faction_of(wname, actor):
    """The pack an override block goes to: by weapon name (USA..., CH..., GL..., S-prefixed ShockWave copies), else by the first actor."""
    for pat, fac in ((r"^S?USA|^SUSA", "usa"), (r"^S?CH", "china"), (r"^S?GL", "gla")):
        if re.match(pat, wname):
            return fac
    return actor.split("_")[0]


def damage_warheads(wn):
    """[(key, versus dict)] for every SpreadDamage / TargetDamage warhead with a Damage value."""
    out = []
    for k in wn.children:
        if k.key.split("@")[0] == "Warhead" and k.value in ("SpreadDamage", "TargetDamage"):
            d = k.child("Damage")
            v = k.child("Versus")
            out.append((k.key, k.value, {c.key: fid.num(c.value) for c in v.children} if v is not None else {}, bool(d is not None and d.value)))
    return out


def dominant_armors(rs, retail, solid):
    """{cameo type: (retail armor name, count, total, {armor: count})} and the armor record by name."""
    by_type = collections.defaultdict(collections.Counter)
    rec = {}
    for x in solid:
        n = rs.resolve(x["actor"])
        ar = retail[x["object"]].get("armorResolved")
        a = n.child("Armor") if n is not None else None
        t = a.child("Type").value.strip() if a is not None and a.child("Type") is not None and a.child("Type").value else None
        if t and ar:
            by_type[t][ar["name"]] += 1
            rec[ar["name"]] = ar
    return {t: (c.most_common(1)[0][0], c.most_common(1)[0][1], sum(c.values()), dict(c)) for t, c in by_type.items()}, rec


def plan(rs):
    retail = {r["object"]: r for r in json.loads(fid.RETAIL.read_text(encoding="utf-8"))["objects"]}
    solid = [x for x in json.loads(fid.MAP.read_text(encoding="utf-8"))["actors"]
             if x.get("confidence") in ("EXACT", "STRONG") and x.get("object") in retail and not fid.SKIP.search(x["actor"])]
    dom, rec = dominant_armors(rs, retail, solid)
    ours = w.own_weapon_files()
    types, first_actor = collections.defaultdict(set), {}
    for x in solid:
        n = rs.resolve(x["actor"])
        rw = retail[x["object"]].get("weaponPrimaryResolved") or {}
        if n is None or not rw.get("damageType"):
            continue
        for c in n.children:
            if c.key.split("@")[0] == "Armament" and "GARRISON" not in c.key.upper() and c.child("Weapon") is not None:
                wname = c.child("Weapon").value.strip()
                types[wname].add(rw["damageType"])
                first_actor.setdefault(wname, x["actor"])
                break
    todo, skipped = [], []
    for wname, dts in sorted(types.items()):
        if len(dts) != 1 or not wname[0].isupper() or "Garrison" in wname:   # garrison weapons inherit the table of the weapon they copy
            continue
        dt = next(iter(dts))
        if dt in SPECIAL:
            continue
        wn = rs.resolve_weapon(wname)
        if wn is None:
            continue
        for key, kind, vs, has_damage in damage_warheads(wn):
            if not has_damage:
                continue
            for t, (armor, _n, _tot, _all) in dom.items():
                ar = rec[armor]
                target = int(round(ar["multipliers"].get(dt, ar["defaultMultiplier"]) * 100 / 5.0)) * 5
                cur = vs.get(t, 100)
                if abs(cur - target) > TOL:
                    todo.append({"weapon": wname, "wkey": key, "wkind": kind, "type": t, "cur": cur, "target": target,
                                 "dt": dt, "armor": armor, "ours": wname in ours, "faction": faction_of(wname, first_actor[wname])})
    return todo, dom, ours


def group(todo):
    g = collections.OrderedDict()
    for r in todo:
        g.setdefault((r["weapon"], r["wkey"], r["wkind"], r["ours"], r["faction"]), []).append(r)
    return g


def in_place(raw: bytes, wname, wkey, entries):
    """Edit our own weapon block: Versus lines under warhead `wkey`, adding the warhead node or Versus node if missing."""
    s, e, nl = fv.weapon_span(raw, wname)
    body = raw[s:e]
    wh = re.search(rb"(?m)^\t" + re.escape(wkey.encode()) + rb":[^\r\n]*\r?\n", body)
    lines = lambda es: b"".join(b"\t\t\t" + t.encode() + b": " + str(v).encode() + nl for t, v in es)
    if not wh:
        kind = entries[0][2]
        add = b"\t" + wkey.encode() + b": " + kind.encode() + nl + b"\t\tVersus:" + nl + lines([(t, v) for t, v, _k in entries])
        return raw[:s] + body.rstrip(b"\r\n") + nl + add + body[len(body.rstrip(b"\r\n")):] + raw[e:]
    rest = body[wh.end():]
    nxt = re.search(rb"(?m)^\t\S", rest)
    wbody = rest[:nxt.start()] if nxt else rest
    base = s + wh.end()
    v = re.search(rb"(?m)^\t\tVersus:[ \t]*\r?\n", wbody)
    if not v:
        return raw[:base] + b"\t\tVersus:" + nl + lines([(t, x) for t, x, _k in entries]) + raw[base:]
    kids = re.match(rb"(?:\t\t\t[^\r\n]*\r?\n)*", wbody[v.end():]).group(0)
    kb = base + v.end()
    new = kids
    for t, val, _k in entries:
        m = re.search(rb"(?m)^(\t\t\t" + re.escape(t.encode()) + rb": )[^\r\n]*(\r?\n)", new)
        if m:
            new = new[:m.start()] + m.group(1) + str(val).encode() + m.group(2) + new[m.end():]
        else:
            new += b"\t\t\t" + t.encode() + b": " + str(val).encode() + nl
    return raw[:kb] + new + raw[kb + len(kids):]


def override_block(wname, warheads):
    """warheads: [(key, kind, [(type, value)])] -> text of one override block (LF; converted by the caller)."""
    out = [wname + ":"]
    for key, kind, es in warheads:
        out += ["\t" + key + ": " + kind, "\t\tVersus:"] + ["\t\t\t%s: %d" % (t, v) for t, v in es]
    return out


def pack_file(faction):
    return GEN / FACTION_DIR.get(faction, "USA") / "yaml" / "weapons.yaml"


def apply_all(todo):
    g = group(todo)
    # 1) own weapons: in place
    for (wname, wkey, kind, is_ours, fac), es in g.items():
        if is_ours:
            path = w.own_weapon_files()[wname]
            path.write_bytes(in_place(path.read_bytes(), wname, wkey, [(r["type"], r["target"], kind) for r in es]))
    # 2) upstream weapons: one appended block per weapon (all its warheads), per faction file
    per_file = collections.defaultdict(lambda: collections.OrderedDict())
    for (wname, wkey, kind, is_ours, fac), es in g.items():
        if not is_ours:
            per_file[pack_file(fac)].setdefault(wname, []).append((wkey, kind, [(r["type"], r["target"]) for r in es]))
    for path, blocks in per_file.items():
        raw = path.read_bytes()
        nl = b"\r\n" if b"\r\n" in raw else b"\n"
        text = raw.decode("utf-8")
        have = re.search(r"(?m)^" + re.escape(BEGIN) + r"\r?\n", text)
        new_lines = []
        for wname, whs in blocks.items():
            new_lines += override_block(wname, whs)
        add = nl.decode().join(new_lines) + nl.decode()
        if have:                                   # keep one marked region: add blocks before its end marker
            endm = re.search(r"(?m)^" + re.escape(END) + r"\r?\n?", text)
            text = text[:endm.start()] + add + text[endm.start():]
        else:
            text = text.rstrip("\r\n") + nl.decode() + nl.decode() + BEGIN + nl.decode() + add + END + nl.decode()
        path.write_bytes(text.encode("utf-8"))


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    args = ap.parse_args()
    rs = arm.w.miniyaml.Ruleset(arm.ARCH)
    todo, dom, ours = plan(rs)
    lines = ["Armor overrides, 2026-11-12", "", "RETAIL ARMOR CHOSEN PER CAMEO ARMOR TYPE (most Generals actors mapped EXACT or STRONG):",
             "%-9s %-28s %s" % ("type", "chosen retail armor", "count of actors / total, all armors seen")]
    for t, (a, n, tot, allc) in sorted(dom.items(), key=lambda kv: -kv[1][2]):
        lines.append("%-9s %-28s %d of %d   %s" % (t, a, n, tot, dict(sorted(allc.items(), key=lambda kv: -kv[1]))))
    lines += ["", "OVERRIDES: %d (weapon, warhead, armor type) cells in %d weapons" % (len(todo), len({r["weapon"] for r in todo})),
              "%-30s %-14s %-9s %-18s %5s -> %-5s %s" % ("weapon", "warhead", "type", "retail damage type", "now", "retail", "where")]
    for r in sorted(todo, key=lambda r: (-abs(r["cur"] - r["target"]), r["weapon"])):
        lines.append("%-30s %-14s %-9s %-18s %5d -> %-5d %s" % (r["weapon"], r["wkey"], r["type"], r["dt"], r["cur"], r["target"],
                     "in place (our pack)" if r["ours"] else "override block in %s" % pack_file(r["faction"]).parent.parent.name))
    print(lines[2 + len(dom) + 3] if False else "%d override cells in %d weapons (%d of them in upstream-defined weapons)" % (
        len(todo), len({r['weapon'] for r in todo}), len({r['weapon'] for r in todo if not r['ours']})))
    if args.check:
        OUT.write_text("\n".join(lines) + "\n", encoding="utf-8")
    if args.apply and todo:
        apply_all(todo)
    if args.verify:
        return 1 if todo else 0
    return 0


if __name__ == "__main__":
    sys.exit(main())
