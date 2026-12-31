#!/usr/bin/env python3
"""Set the retail-fidelity outliers that are unexplained and have a clean scale back to retail.

SOURCE: `audit-fidelity-vs-retail.py`. It joins each Generals actor to its retail object, classifies
every cell that differs from retail as drone, deliberate variant or unexplained (with evidence), and
marks an unexplained cell FIXABLE when its field has a clean scale (cost x1, vehicle health x100,
vehicle and infantry speed x2.5). This tool takes exactly those cells and writes the retail-scale
target into the actor's own definition. Nothing else is touched; loose-scale fields (infantry and
structure health, aircraft health, range, damage) are reported by the audit and left alone.

THE EDIT. The value goes in the actor's own block, under `Valued: Cost`, `Health: HP` or
`Mobile: Speed`. If the actor already sets it, that line changes. If it inherits the value, the
tool adds the node (or the key) to the actor's block, which overrides the parent. It refuses any
actor defined in more than one file, or in none under `ContentPacks/Generals`. Line endings are kept.

ONE MANUAL ROW (`MANUAL`): `gla_demolitionscudstorm` costs 2500 against retail 5000, and every other
Scud Storm in the mod is 5000. The audit classifies it as a variant (its name carries "Demolition"),
so it is listed here by hand with that evidence.

    py tools/fix-fidelity-outliers.py --check
    py tools/fix-fidelity-outliers.py --apply
    py tools/fix-fidelity-outliers.py --verify
"""
from __future__ import annotations

import argparse
import glob
import importlib.util
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location("fid", HERE / "audit-fidelity-vs-retail.py")
fid = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fid)

GEN = fid.ARCH / "mods" / "cameo" / "ContentPacks" / "Generals"
# (2026-11-19): once tools/fix-generals-health.py has run, a Generals actor's hit points live in a GeneralsHealth node, never a plain Health beside it
HP_NODE = "GeneralsHealth" if (GEN / "USA" / "yaml" / "health_retail.yaml").is_file() else "Health"
NODE = {"cost": ("Valued", "Cost"), "hp": (HP_NODE, "HP"), "speed": ("Mobile", "Speed")}
MANUAL = [("gla_demolitionscudstorm", "cost", 5000,
           "retail GLAScudStorm costs 5000 and every other Scud Storm in the mod does; the Demolition General's "
           "copy alone is half price")]


def find_file(actor: str):
    hits = []
    for f in glob.glob(str(GEN / "*" / "yaml" / "*.yaml")):
        if "sequences" in f or "weapons" in f:
            continue
        if re.search(rb"(?m)^" + re.escape(actor.encode()) + rb":[ \t]*\r?$", pathlib.Path(f).read_bytes()):
            hits.append(pathlib.Path(f))
    if len(hits) > 1:
        # 2026-12-03: later patch tools write override blocks of the same actor into their own files, so "exactly one file" no longer holds for 500 of
        # 651 actors. The defining file is the one whose block carries the actor's own `Inherits:` (exactly one for 486 of those 500).
        hits = [h for h in hits if has_inherits(h, actor)]
    return hits[0] if len(hits) == 1 else None


def has_inherits(path, actor: str) -> bool:
    raw = pathlib.Path(path).read_bytes()
    m = re.search(rb"(?m)^" + re.escape(actor.encode()) + rb":[ \t]*\r?\n", raw)
    nxt = re.search(rb"(?m)^\S", raw[m.end():])
    return bool(re.search(rb"(?m)^\tInherits(@\w+)?:", raw[m.end(): m.end() + (nxt.start() if nxt else len(raw))]))


def block_span(raw: bytes, actor: str):
    m = re.search(rb"(?m)^" + re.escape(actor.encode()) + rb":[ \t]*(\r?\n)", raw)
    nxt = re.search(rb"(?m)^\S", raw[m.end():])
    return m.end(), m.end() + (nxt.start() if nxt else len(raw) - m.end()), m.group(1)


def current(raw: bytes, actor: str, field: str):
    """The value the actor's OWN block sets, or None if it inherits."""
    s, e, _nl = block_span(raw, actor)
    node, key = NODE[field]
    m = re.search(rb"(?m)^\t" + node.encode() + rb":[ \t]*\r?\n((?:\t\t[^\r\n]*\r?\n)*)", raw[s:e])
    if not m:
        return None
    k = re.search(rb"(?m)^\t\t" + key.encode() + rb": *([\d.]+)", m.group(1))
    return float(k.group(1)) if k else None


def set_value(raw: bytes, actor: str, field: str, value: int) -> bytes:
    s, e, nl = block_span(raw, actor)
    node, key = NODE[field]
    body = raw[s:e]
    m = re.search(rb"(?m)^\t" + node.encode() + rb":[ \t]*\r?\n", body)
    line = b"\t\t" + key.encode() + b": " + str(value).encode() + nl
    if m:
        # only this node's own children (the run of two-tab lines after it), and any value on the key,
        # with or without a trailing comment: an existing key is replaced, never added a second time
        kids = re.match(rb"(?:\t\t[^\r\n]*\r?\n)*", body[m.end():])
        k = re.search(rb"(?m)^\t\t" + key.encode() + rb":[^\r\n]*\r?\n", kids.group(0))
        if k:                                   # the actor sets it: change the line
            a = s + m.end() + k.start()
            return raw[:a] + line + raw[a + len(k.group(0)):]
        return raw[:s + m.end()] + line + raw[s + m.end():]   # node present, key inherited: add the key
    stripped = body.rstrip(b"\r\n")
    tail = body[len(stripped):]
    return raw[:s] + stripped + nl + b"\t" + node.encode() + b":" + nl + line + tail + raw[e:]


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--check", action="store_true")
    g.add_argument("--apply", action="store_true")
    g.add_argument("--verify", action="store_true")
    args = ap.parse_args()

    res = fid.analyze(fid.miniyaml.Ruleset(fid.ARCH))
    rows = [(c["actor"], c["field"], c["target"], "%s %s: Cameo %.6g vs retail %.6g" % (c["class"], c["field"], c["cameo"], c["retail"]))
            for c in res["cells"] if c["fixable"]]
    rows += MANUAL
    bad = 0
    for actor, field, target, why in rows:
        path = find_file(actor)
        if path is None:
            print("FAIL %s: not defined in exactly one Generals file" % actor)
            bad += 1
            continue
        raw = path.read_bytes()
        have = current(raw, actor, field)
        state = "done" if have == target else "todo"
        print("%-28s %-5s -> %-6s [%s, %s]  %s" % (actor, field, target, state,
              "own value %s" % (int(have) if have is not None else "inherited"), why[:90]))
        if args.apply and state == "todo":
            path.write_bytes(set_value(raw, actor, field, target))
    if args.verify:
        left = [r for r in rows if current(find_file(r[0]).read_bytes(), r[0], r[1]) != r[2]]
        print("verify: %d of %d fix rows not yet at the target" % (len(left), len(rows)))
        return 1 if left else 0
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
