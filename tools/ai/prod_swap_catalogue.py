#!/usr/bin/env python3
"""PROD-TRANSFER-01 catalogue: one row per actor that a Prerequisites token disables.

Reads the rule yaml through tools/audit/miniyaml.py (inherits flattened). For each buildable
actor with a negated token (!T or ~!T) it lists the buildable actors of the same queue that
enable T (T or ~T). The result follows the engine's order (ProductionQueue.ResolveReplacementActor):

  declared        ReplacedInQueue: Actors: lists the replacement(s); this step is authoritative
  token-unique    exactly one candidate and no declaration (the engine's shared-token step)
  role-unique     several candidates, no declaration, and the tiebreak leaves exactly one
  UNMAPPED        several candidates, no declaration, and the tiebreak leaves none (refund)
  no-replacement  no candidate and no declaration (refund; intended removals are allow-listed)

Tiebreak (USER 12-18, pending/PROD_TRANSFER_USER_CONTENT_LIST_01.md item 1, applied as a rule):
a candidate that can never be built is dropped first (a ~disabled prerequisite; nothing grants
the token DEAD_TOKEN). The candidates with the actor's BuildPaletteOrder are kept. If exactly one
remains it is the answer; if several remain, the answer is the one with the same role template
(Inherits@Template, walking the actor's own Inherits chain). An empty same-palette set gives no answer.

Token gaps (token_gaps): a DECLARED actor with a disabled token that no declared replacement
enables. The row is "declared", so the row check cannot see the gap; the gap report names the
token, its candidates and the tiebreak answer.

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

# The mod's dead-content marker: ~disabled hides an actor for good, because no content grants the
# token (165 uses; no Prerequisite or ProvidesPrerequisite line provides it).
DEAD_TOKEN = "disabled"


def _tokens(value):
    return [t.strip() for t in (value or "").split(",") if t.strip()]


def _split(token):
    """(negated, name): '~!X' and '!X' are negated; '~X' and 'X' are positive."""
    bare = token.lstrip("~")
    return bare.startswith("!"), bare.lstrip("!")


class Facts:
    def __init__(self, queues, enables, disables, declared, palette=None):
        self.queues = queues
        self.enables = enables
        self.disables = disables
        self.declared = declared
        self.palette = palette
        self.templates = frozenset()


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
    palette = next((c.value for b in buildables for c in b.children if c.key == "BuildPaletteOrder"), None)
    replaced = node.child("ReplacedInQueue")
    declared = _tokens(replaced.get("Actors")) if replaced is not None else []
    return Facts(queues, enables, disables, declared, palette)


def _faction(name):
    parts = name.split("_")
    return "_".join(parts[:2]) if len(parts) > 2 else name


def load_allow(path=ALLOW):
    if not path.exists():
        return {"min_rows": 0, "unmapped": {}, "exclusive_pairs": [], "buildable_together": [], "token_gaps": []}
    return json.loads(path.read_text(encoding="utf-8"))


def _role_templates(rs, name, _seen=frozenset()):
    """The role template(s) of an actor: its Inherits@Template values, walking its own Inherits chain.
    The resolved node drops the Inherits@ keys, so this reads the raw node."""
    raw = rs.actors.get(name)
    if raw is None or name in _seen:
        return frozenset()
    out = set()
    for key, value in rs.inherits_of(raw):
        if key == "Inherits@Template":
            out.add(value)
        elif not value.startswith("^"):
            out |= _role_templates(rs, value, _seen | {name})
    return frozenset(out)


def _info(rs):
    info = {}
    for name in sorted(n for n in rs.actors if not n.startswith("^")):
        node = rs.resolve(name)
        f = _facts(node) if node is not None else None
        if f is not None:
            f.templates = _role_templates(rs, name)
            info[name] = f
    return info


def tiebreak(info, actor, cands):
    """The one replacement among cands for actor, or None (see the module docstring)."""
    live = [c for c in cands if DEAD_TOKEN not in info[c].enables]
    pal = info[actor].palette
    same_palette = [c for c in live if pal is not None and info[c].palette == pal]
    if len(same_palette) == 1:
        return same_palette[0]
    same_role = [c for c in same_palette if info[c].templates & info[actor].templates]
    return same_role[0] if len(same_role) == 1 else None


def analyse(rs, info=None):
    """Return (rows, problems). A row is a dict; a problem is (kind, actor, detail)."""
    info = _info(rs) if info is None else info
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
        resolved = None
        if f.declared:
            result = "declared"
        elif len(cands) == 1:
            result, resolved = "token-unique", cands[0]
        elif not cands:
            result = "no-replacement"
        else:
            resolved = tiebreak(info, name, cands)
            result = "role-unique" if resolved else "UNMAPPED"
        rows.append({
            "actor": name,
            "faction": _faction(name),
            "queues": sorted(f.queues),
            "disables": sorted(f.disables),
            "candidates": cands,
            "declared": list(f.declared),
            "result": result,
            "resolved": resolved,
        })
    return rows, problems


def token_gaps(info):
    """Disabled tokens of a DECLARED actor that no declared replacement enables.
    Each gap is a dict: actor, token, candidates, resolved (the tiebreak answer, or None)."""
    gaps = []
    for name in sorted(info):
        f = info[name]
        if not f.declared:
            continue
        for t in sorted(f.disables):
            cands = sorted(m for m, g in info.items()
                           if m != name and (g.queues & f.queues) and t in g.enables)
            if not cands or any(d in cands for d in f.declared):
                continue
            gaps.append({"actor": name, "token": t, "candidates": cands,
                         "resolved": tiebreak(info, name, cands)})
    return gaps


def analyse_pairs(rs, info=None):
    """(owner, a, b) for declared pairs that no negated token separates (possibly buildable together)."""
    info = _info(rs) if info is None else info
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
    ap.add_argument("--json", metavar="PATH", help="write all rows, problems and token gaps as JSON")
    args = ap.parse_args(argv)
    rs = miniyaml.Ruleset(ROOT)
    info = _info(rs)
    rows, problems = analyse(rs, info)
    gaps = token_gaps(info)
    counts = {}
    for r in rows:
        counts[r["result"]] = counts.get(r["result"], 0) + 1
    print(f"rows: {len(rows)}  " + "  ".join(f"{k}={v}" for k, v in sorted(counts.items())))
    for r in rows:
        if r["result"] == "UNMAPPED":
            print(f"UNMAPPED {r['actor']} ({r['faction']}) disables {r['disables']} candidates {r['candidates']}")
        elif r["result"] == "role-unique":
            print(f"ROLE-UNIQUE {r['actor']} -> {r['resolved']} (candidates {r['candidates']})")
    for g in gaps:
        print(f"TOKEN-GAP {g['actor']} token {g['token']} candidates {g['candidates']} resolved {g['resolved']}")
    for p in problems:
        print("PROBLEM", *p)
    if args.json:
        pathlib.Path(args.json).write_text(
            json.dumps({"rows": rows, "problems": problems, "token_gaps": gaps}, indent=1), encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
