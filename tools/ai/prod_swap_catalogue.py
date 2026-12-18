#!/usr/bin/env python3
"""PROD-TRANSFER-01 catalogue: one row per actor that a Prerequisites token disables.

Reads the rule yaml through tools/audit/miniyaml.py (inherits flattened). For each buildable
actor with a negated token (!T or ~!T) it lists the buildable actors of the same queue that
enable T (T or ~T). The result follows the engine's order (ProductionQueue.ResolveReplacementActor):

  declared        ReplacedInQueue: Actors: lists the replacement(s); this step is authoritative
  token-unique    exactly one candidate and no declaration (the engine's shared-token step)
  UNMAPPED        more than one candidate and no declaration (the engine refunds)
  no-replacement  no candidate and no declaration (refund; intended removals are allow-listed)

Problems (checked by tools/tests/test_prod_swap_catalogue.py): a declared actor that does not
exist or is not in the same queue; two declared actors that are not mutually exclusive.

Scope: unit and building queues only. Items in the Research, Upgrades and Promotions queues are
upgrades and promotions, not actors being replaced; they are out of scope and produce no rows.

Usage: python tools/ai/prod_swap_catalogue.py [--json PATH]
"""
from __future__ import annotations

import argparse
import json
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tools" / "audit"))
import miniyaml  # noqa: E402

ALLOW = ROOT / "tools" / "ai" / "prod_swap_allowlist.json"

# Scope: unit and building queues only (the design's measure). Research, Upgrades and Promotions
# hold upgrades and promotions; their swaps are listed as out of scope, not checked here.
NON_UNIT_QUEUES = frozenset({"Research", "Upgrades", "Promotions"})


def _tokens(value):
    return [t.strip() for t in (value or "").split(",") if t.strip()]


def _split(token):
    """(negated, name): '~!X' and '!X' are negated; '~X' and 'X' are positive."""
    bare = token.lstrip("~")
    return bare.startswith("!"), bare.lstrip("!")


class Facts:
    def __init__(self, queues, enables, disables, declared):
        self.queues = queues
        self.enables = enables
        self.disables = disables
        self.declared = declared


def _facts(node):
    buildables = node.children_named("Buildable")
    if not buildables:
        return None
    queues, enables, disables = set(), set(), set()
    for b in buildables:
        queues |= set(_tokens(" ".join(c.value for c in b.children if c.key == "Queue")))
    queues -= NON_UNIT_QUEUES
    if not queues:
        return None
    for b in buildables:
        for c in b.children:
            if c.key == "Prerequisites":
                for t in _tokens(c.value):
                    neg, name = _split(t)
                    (disables if neg else enables).add(name)
    replaced = node.child("ReplacedInQueue")
    declared = _tokens(replaced.get("Actors")) if replaced is not None else []
    return Facts(queues, enables, disables, declared)


def _faction(name):
    parts = name.split("_")
    return "_".join(parts[:2]) if len(parts) > 2 else name


def load_allow(path=ALLOW):
    if not path.exists():
        return {"min_rows": 0, "unmapped": {}, "exclusive_pairs": []}
    return json.loads(path.read_text(encoding="utf-8"))


def analyse(rs):
    """Return (rows, problems). A row is a dict; a problem is (kind, actor, detail)."""
    info = {}
    for name in sorted(n for n in rs.actors if not n.startswith("^")):
        node = rs.resolve(name)
        if node is None:
            continue
        f = _facts(node)
        if f is not None:
            info[name] = f

    rows, problems = [], []
    for name in sorted(info):
        f = info[name]
        if not f.disables:
            continue
        cands = sorted(m for m, g in info.items()
                       if m != name and (g.queues & f.queues) and (g.enables & f.disables))
        for d in f.declared:
            if d not in info:
                problems.append(("declared-missing", name, d))
            elif not (info[d].queues & f.queues):
                problems.append(("declared-other-queue", name, d))
        if f.declared:
            result = "declared"
        elif len(cands) == 1:
            result = "token-unique"
        elif not cands:
            result = "no-replacement"
        else:
            result = "UNMAPPED"
        rows.append({
            "actor": name,
            "faction": _faction(name),
            "queues": sorted(f.queues),
            "disables": sorted(f.disables),
            "candidates": cands,
            "declared": list(f.declared),
            "result": result,
        })
    return rows, problems


def analyse_pairs(rs):
    """(owner, a, b) for declared pairs that no negated token separates (possibly buildable together)."""
    info = {}
    for name in sorted(n for n in rs.actors if not n.startswith("^")):
        node = rs.resolve(name)
        f = _facts(node) if node is not None else None
        if f is not None:
            info[name] = f
    out = []
    for name in sorted(info):
        decl = info[name].declared
        for i, a in enumerate(decl):
            for b in decl[i + 1:]:
                if a not in info or b not in info:
                    continue
                fa, fb = info[a], info[b]
                separated = bool(fa.disables & fb.enables) or bool(fb.disables & fa.enables)
                if not separated:
                    out.append((name, a, b))
    return out


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--json", metavar="PATH", help="write all rows and problems as JSON")
    args = ap.parse_args(argv)
    rs = miniyaml.Ruleset(ROOT)
    rows, problems = analyse(rs)
    counts = {}
    for r in rows:
        counts[r["result"]] = counts.get(r["result"], 0) + 1
    print(f"rows: {len(rows)}  " + "  ".join(f"{k}={v}" for k, v in sorted(counts.items())))
    for r in rows:
        if r["result"] == "UNMAPPED":
            print(f"UNMAPPED {r['actor']} ({r['faction']}) disables {r['disables']} candidates {r['candidates']}")
    for p in problems:
        print("PROBLEM", *p)
    if args.json:
        pathlib.Path(args.json).write_text(json.dumps({"rows": rows, "problems": problems}, indent=1), encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
