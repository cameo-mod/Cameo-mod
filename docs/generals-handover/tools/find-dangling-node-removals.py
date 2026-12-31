#!/usr/bin/env python3
"""Find `-Key:` removals whose target does not exist, at ANY depth, in ANY
manifest section (rules, weapons, sequences).

The boot dies with

    cameo|weapons/shockwave.yaml:1023: There are no elements with key
    `Warhead@1Dam` to remove

and nothing in the audit suite can see this class, for a specific reason:
upstream's `miniyaml._merge_into` applies a removal only `if any(n.key ==
target ...)` and otherwise silently drops it.  That permissiveness is right for
an audit resolver and wrong for predicting a boot, so this tool does NOT reuse
`_merge_into`.  It replays the ENGINE's own algorithm out of
`engine/OpenRA.Game/MiniYaml.cs`:

    MergeSelfPartial -> MergePartial (per file, aggregated)
      -> ResolveInherits per top-level key
      -> a final ResolveInherits pass for top-level removals

Parsing still goes through upstream's `miniyaml.load`; only the merge/resolve
semantics are reimplemented, and only because they must match the engine
exactly.  Behaviours copied deliberately, each of which changes the answer:

* A removal is checked against what is resolved SO FAR: parents in `Inherits`
  order plus earlier siblings.  Order matters, so this is a walk, not a set test.
* Nested removals inside a node that does NOT exist in the parent are still
  resolved (`MergeIntoResolved` calls `ResolveInherits` on the merged value even
  when `existingNode` is null), so they throw against an empty list.  A scan that
  only checked overrides of inherited nodes would miss them.
* `MergePartial` uses the RAW child lists; `WeakResolveRemovals` feeds only the
  duplicate-key conflict check, so removals survive the file merge and are
  resolved later.  Upstream's `_merge_files` consumes them at merge time instead,
  which is why a weapon defined in two files resolves differently there.

Why the class exists at all: the dormant content was written against the
pre-ContentPacks weapon monolith.  `usa_decontamination` inherits `Flamer` and
removes `Warhead@1Dam`, but the live `Flamer` in
`ContentPacks/RedAlert/Shared/yaml/weapons.yaml` now tags its warheads
`@Flame_Light`, `@Glow`, `@Smudge`.  The old tag names are simply gone.

SELF-CHECK, and the reason to trust the numbers: run with the dormant content
DISABLED and the answer must be 0.  The live tree boots today, so any finding
there is a bug in this mirror rather than a defect in the mod.  `--self-check`
asserts exactly that.

Usage:
    py tools/find-dangling-node-removals.py                  # all sections
    py tools/find-dangling-node-removals.py --section weapons
    py tools/find-dangling-node-removals.py --self-check     # expect 0 findings
    py tools/find-dangling-node-removals.py --json out.json
"""

from __future__ import annotations

import argparse
import collections
import gc
import json
import pathlib
import sys

ARCHIVE = pathlib.Path(
    __import__("os").environ.get("GENERALS_SOURCES", "<set this: GENERALS_SOURCES>") +
    r"\Cameo-mod (archive)"
)
sys.path.insert(0, str(ARCHIVE / "tools/audit"))

import miniyaml  # noqa: E402
from miniyaml import Node  # noqa: E402


# --------------------------------------------------------------------------- #
# Engine mirror: MiniYaml.cs
# --------------------------------------------------------------------------- #

SPACES_PER_LEVEL = 4  # MiniYaml.cs:109


def engine_indent(line: str):
    """(level, rest) using the engine's rule from MiniYaml.cs:236-257.

    A TAB is worth one level outright; SPACES only advance a level once four have
    accumulated, and a leftover run of fewer than four contributes nothing.

    Upstream's `miniyaml.load` instead does
        indent = len(s) - len(s.lstrip("\\t "))
    which counts one space as one whole level. The two agree on cleanly tabbed
    files and disagree the moment a line mixes them, which real files here do:
    `sequences/shared_effects.yaml:230` indents `idle:` with SPACE+TAB while its
    `Filename:` child uses TAB+TAB. The engine reads those as levels 1 and 2, so
    Filename is a child of idle; upstream reads both as 2 and makes Filename a
    SIBLING of idle, i.e. a bogus sequence named "Filename" on image tscloud1.
    That difference is what a naive port of this checker reports as a false
    positive, and it applies equally to upstream's own 74 audits.
    """
    level = spaces = i = 0
    while i < len(line):
        c = line[i]
        if c == " ":
            spaces += 1
            if spaces >= SPACES_PER_LEVEL:
                spaces = 0
                level += 1
            i += 1
        elif c == "\t":
            level += 1
            i += 1
        else:
            break
    return level, line[i:]


def engine_load(path: pathlib.Path) -> list:
    """miniyaml.load, but with the engine's indentation rule."""
    root: list = []
    stack = [(-1, None)]
    text = pathlib.Path(path).read_text(encoding="utf-8-sig", errors="replace")
    for lineno, raw in enumerate(text.splitlines(), 1):
        stripped = miniyaml._strip_comment(raw)
        if not stripped.strip():
            continue
        level, rest = engine_indent(stripped)
        key, _, val = rest.partition(":")
        node = Node(key.strip(), val.strip(), [], str(path), lineno)
        while stack and stack[-1][0] >= level:
            stack.pop()
        parent = stack[-1][1]
        (parent.children if parent else root).append(node)
        stack.append((level, node))
    return root


def _last_index_of(nodes: list[Node], key: str) -> int:
    for i in range(len(nodes) - 1, -1, -1):
        if nodes[i].key == key:
            return i
    return -1


def _index_of(nodes: list[Node], key: str) -> int:
    for i, n in enumerate(nodes):
        if n.key == key:
            return i
    return -1


def merge_partial_children(existing: list[Node], override: list[Node]) -> list[Node]:
    """MiniYaml.MergePartial(IReadOnlyCollection, IReadOnlyCollection).

    Removal nodes are APPENDED, never applied, so they survive to
    ResolveInherits.  A plain node whose previous occurrence is separated from it
    by a removal is appended too, so the removal still lands between them.
    """
    if not existing:
        return list(override)
    if not override:
        return list(existing)

    ret: list[Node] = []
    last: dict[str, int] = {}  # key -> index of its last node in ret (nodes are only appended or replaced under the same key)

    def merge_node(node: Node) -> None:
        if node.key is None:
            return
        prev_i = -1 if node.key.startswith("-") else last.get(node.key, -1)
        if prev_i == -1 or last.get("-" + node.key, -1) > prev_i:
            last[node.key] = len(ret)
            ret.append(node)
            return
        ret[prev_i] = merge_partial_node(ret[prev_i], node)

    for n in existing:
        merge_node(n)
    for n in override:
        merge_node(n)
    return ret


def merge_partial_node(existing: Node | None, override: Node) -> Node:
    """MiniYaml.MergePartial(MiniYaml, MiniYaml): override value wins, children merge."""
    if existing is None:
        return override
    value = override.value if override.value else existing.value
    return Node(override.key, value,
                merge_partial_children(existing.children, override.children),
                override.file, override.line)


def merge_self_partial(nodes: list[Node]) -> list[Node]:
    """MiniYaml.MergeSelfPartial: fold duplicate keys within one file."""
    keys: set[str] = set()
    ret: list[Node] = []
    for n in nodes:
        if n.key is None:
            continue
        if n.key not in keys:
            keys.add(n.key)
            ret.append(n)
        else:
            i = _index_of(ret, n.key)
            ret[i] = merge_partial_node(ret[i], n)
    return ret


def resolve_inherits(children: list[Node], tree: dict[str, Node],
                     inherited: frozenset, findings: list, owner: str) -> list[Node]:
    """MiniYaml.ResolveInherits, recording removals instead of throwing."""
    if not children:
        return []

    resolved: list[Node] = []
    resolved_keys: set[str] = set()

    for n in children:
        if n.key == "Inherits" or n.key.startswith("Inherits@"):
            parent = tree.get(n.value)
            if parent is None or n.value in inherited:
                # Dangling / repeated parent is a different class, already
                # covered by find-dangling-weapon-inherits.py.  Skip it so this
                # tool reports only its own class.
                continue
            for r in resolve_inherits(parent.children, tree,
                                      inherited | {n.value}, findings, owner):
                merge_into_resolved(r, resolved, resolved_keys, tree,
                                    inherited | {n.value}, findings, owner)
        elif n.key.startswith("-"):
            removed = n.key[1:]
            if not any(r.key == removed for r in resolved):
                findings.append({
                    "owner": owner,
                    "key": removed,
                    "file": str(n.file),
                    "line": n.line,
                    "available": sorted({r.key for r in resolved}),
                })
            else:
                resolved[:] = [r for r in resolved if r.key != removed]
                resolved_keys.discard(removed)
        else:
            merge_into_resolved(n, resolved, resolved_keys, tree,
                                inherited, findings, owner)

    return resolved


def merge_into_resolved(override: Node, existing_nodes: list[Node],
                        existing_keys: set, tree: dict[str, Node],
                        inherited: frozenset, findings: list, owner: str) -> None:
    """MiniYaml.MergeIntoResolved."""
    existing_index = -1
    existing_node = None
    if override.key in existing_keys:
        existing_index = _index_of(existing_nodes, override.key)
        existing_node = existing_nodes[existing_index]
    else:
        existing_keys.add(override.key)

    merged = merge_partial_node(existing_node, override)
    # Runs even when existing_node is None: that is how a nested removal inside
    # a brand-new node gets checked against an empty resolved list.
    nodes = resolve_inherits(merged.children, tree, inherited, findings, owner)

    if existing_node is not None:
        existing_nodes[existing_index] = Node(existing_node.key, merged.value,
                                              nodes, existing_node.file,
                                              existing_node.line)
    else:
        existing_nodes.append(Node(override.key, merged.value, nodes,
                                   override.file, override.line))


# The same resolve for a whole section (December 21st, 2026). A parent used by many blocks was resolved again for each of them: 25 million calls, four fifths of
# the run. A parent's result depends on `inherited` only through the names its own Inherits lines ask for, so it is kept, and used again when none of those names is in
# the chain; otherwise it is resolved the plain way above. What comes out of a resolve has no Inherits and no removal left, so laying it on needs no second resolve.
# Kept apart from resolve_inherits, whose callers may change the nodes they get. --compare proves both ways equal.
def _lay_clean(node: Node, resolved: list[Node], keys: set) -> None:
    if node.key not in keys:
        keys.add(node.key)
        resolved.append(node)
        return
    i = _index_of(resolved, node.key)
    old = resolved[i]
    merged = merge_partial_node(old, node)
    resolved[i] = Node(old.key, merged.value, merged.children, old.file, old.line)


# A list of nodes with no Inherits, no removal and no key twice, all the way down, resolves to itself: the walk below would only copy it. Most of the run's time
# was that copying (720,000 ordinary nodes for 3,295 weapons, and the whole resolved section walked once more for the top-level removals). Kept per list object; the
# entry holds the list, so its id cannot be reused. --compare proves the result equal.
_CLEAN: dict = {}


def is_clean(children: list) -> bool:
    got = _CLEAN.get(id(children))
    if got is not None and got[0] is children:
        return got[1]
    seen: set = set()
    ok = True
    for c in children:
        k = c.key
        if k in seen or k.startswith("-") or k == "Inherits" or k.startswith("Inherits@") or (c.children and not is_clean(c.children)):
            ok = False
            break
        seen.add(k)
    _CLEAN[id(children)] = (children, ok)
    return ok


def resolve_section(children: list[Node], tree: dict[str, Node], inherited: frozenset, findings: list, owner: str,
                    kept: dict, open_names: set, asked: set) -> list[Node]:
    resolved: list[Node] = []
    keys: set[str] = set()
    for n in children:
        if n.key == "Inherits" or n.key.startswith("Inherits@"):
            asked.add(n.value)
            parent = tree.get(n.value)
            if parent is None or n.value in inherited:
                continue
            if n.value not in kept and n.value not in open_names:
                own: list = []
                names: set = set()
                open_names.add(n.value)
                nodes = resolve_section(parent.children, tree, frozenset({n.value}), own, "", kept, open_names, names)
                open_names.discard(n.value)
                kept[n.value] = (nodes, own, names)
            if n.value in kept and inherited.isdisjoint(kept[n.value][2]):
                nodes, own, names = kept[n.value]
                asked |= names
                findings.extend(dict(f, owner=owner) for f in own)
            else:
                nodes = resolve_section(parent.children, tree, inherited | {n.value}, findings, owner, kept, open_names, asked)
            for r in nodes:
                _lay_clean(r, resolved, keys)
        elif n.key.startswith("-"):
            removed = n.key[1:]
            if removed not in keys:
                findings.append({"owner": owner, "key": removed, "file": str(n.file), "line": n.line, "available": sorted(keys)})
            else:
                resolved[:] = [r for r in resolved if r.key != removed]
                keys.discard(removed)
        else:
            i = _index_of(resolved, n.key) if n.key in keys else -1
            old = resolved[i] if i != -1 else None
            merged = merge_partial_node(old, n)
            if not merged.children or is_clean(merged.children):
                if old is None:   # merge_partial_node(None, n) is n itself: nothing to copy
                    keys.add(n.key)
                    resolved.append(merged)
                    continue
                nodes = merged.children
            else:
                nodes = resolve_section(merged.children, tree, inherited, findings, owner, kept, open_names, asked)
            if old is not None:
                resolved[i] = Node(old.key, merged.value, nodes, old.file, old.line)
            else:
                keys.add(n.key)
                resolved.append(Node(n.key, merged.value, nodes, n.file, n.line))
    return resolved


def build_tree(paths: list[pathlib.Path]):
    """MiniYaml.Merge's `tree`: per-file self-merge, then aggregate."""
    acc: list[Node] = []
    for p in paths:
        acc = merge_partial_children(acc, merge_self_partial(engine_load(p)))

    tree: dict[str, Node] = {}
    dupes: list[str] = []
    for n in acc:
        if n.key in tree:
            dupes.append(n.key)
        tree[n.key] = n
    return tree, dupes


def resolve_all(tree: dict[str, Node], plain: bool = False):
    """(findings, resolved top nodes). plain=True is the engine's walk written out one to one; the default reuses parents."""
    findings: list = []
    kept: dict = {}
    resolved_tops: list[Node] = []
    for key, node in tree.items():
        if plain:
            kids = resolve_inherits(node.children, tree, frozenset({key}), findings, key)
        else:
            kids = resolve_section(node.children, tree, frozenset({key}), findings, key, kept, set(), set())
        resolved_tops.append(Node(key, node.value, kids, node.file, node.line))

    # Final pass: whole-block removals at the top level.
    if plain:
        tops = resolve_inherits(resolved_tops, tree, frozenset(), findings, "<top-level>")
    else:
        tops = resolve_section(resolved_tops, tree, frozenset(), findings, "<top-level>", kept, set(), set())
    return findings, tops


def check_section(paths: list[pathlib.Path]):
    tree, dupes = build_tree(paths)
    return resolve_all(tree)[0], dupes


def same_nodes(a: list, b: list) -> bool:
    return len(a) == len(b) and all(x is y or ((x.key, x.value, str(x.file), x.line) == (y.key, y.value, str(y.file), y.line) and same_nodes(x.children, y.children))
                                    for x, y in zip(a, b))


# --------------------------------------------------------------------------- #

SECTIONS = ("rules", "weapons", "sequences")


def main() -> int:
    ap = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--repo-root", type=pathlib.Path, default=ARCHIVE)
    ap.add_argument("--section", choices=SECTIONS, action="append",
                    help="limit to one section (repeatable); default is all three")
    ap.add_argument("--json", type=pathlib.Path)
    ap.add_argument("--self-check", action="store_true",
                    help="assert 0 findings; run with the dormant content DISABLED")
    ap.add_argument("--compare", action="store_true",
                    help="resolve every section both ways (minutes) and assert equal findings and equal nodes")
    args = ap.parse_args()

    gc.disable()  # millions of small nodes and no reference cycles: the collector only walked them again and again
    man = miniyaml.load_manifest(args.repo_root)
    wanted = args.section or list(SECTIONS)

    if args.compare:
        bad = 0
        for section in wanted:
            tree, _ = build_tree(getattr(man, section))
            f1, t1 = resolve_all(tree, plain=True)
            f2, t2 = resolve_all(tree)
            ok = f1 == f2 and same_nodes(t1, t2)
            bad += not ok
            print(f"{section:10} {len(tree)} blocks, {len(f1)} and {len(f2)} findings: {'EQUAL' if ok else 'DIFFERENT'}")
        return 1 if bad else 0

    all_findings: list = []
    for section in wanted:
        paths = getattr(man, section)
        findings, dupes = check_section(paths)
        for f in findings:
            f["section"] = section
        all_findings.extend(findings)
        extra = f"  [{len(dupes)} duplicate top-level keys]" if dupes else ""
        print(f"{section:10} {len(paths):3} files  "
              f"{len(findings):3} dangling removal(s){extra}")

    if all_findings:
        print()
        by_file = collections.Counter(f["file"] for f in all_findings)
        for path, count in by_file.most_common():
            print(f"  {count:3}  {path}")
        print()
        for f in sorted(all_findings, key=lambda x: (x["file"], x["line"])):
            near = ", ".join(f["available"][:6]) or "(nothing resolved)"
            print(f"{f['file']}:{f['line']}: {f['owner']} removes `{f['key']}`")
            print(f"      inherited here: {near}")

    if args.json:
        args.json.write_text(json.dumps(all_findings, indent=2), encoding="utf-8")
        print(f"\nwrote {args.json}")

    if args.self_check:
        if all_findings:
            print("\nSELF-CHECK FAILED: the live tree boots, so these are mirror "
                  "bugs, not mod defects.")
            return 1
        print("\nSELF-CHECK PASSED: 0 findings against the live tree.")
        return 0

    return 1 if all_findings else 0


if __name__ == "__main__":
    raise SystemExit(main())
