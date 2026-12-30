#!/usr/bin/env python3
"""Make upstream's tools/audit/miniyaml.py merge and resolve exactly as the engine does (OpenRA.Game/MiniYaml.cs MergePartial, MergeIntoResolved, ResolveInherits).
Upstream's Ruleset drops a "-Key" line when an actor or weapon is defined in more than one place and Key comes from a parent: _merge_files applies the removal before inheritance, finds nothing and forgets it.
Import it after tools/audit is on sys.path and before cameo_model; or run a script under it:  py engine_rules.py --run SCRIPT [args]
MISSING lists removals with nothing to remove. The game does not start with one, so it must stay empty."""
import pathlib, runpy, sys
MISSING = []


def patch():
    import miniyaml
    if getattr(miniyaml, "_engine_rules", False): return miniyaml
    Node = miniyaml.Node; miniyaml._engine_rules = True; inh = lambda k: k == "Inherits" or k.startswith("Inherits@")
    def last(nodes, key): return next((i for i in range(len(nodes) - 1, -1, -1) if nodes[i].key == key), -1)
    def with_(n, value, children, src=None): return Node(n.key, value, children, (src or n).file, (src or n).line)
    def partial(a, b):
        """Join two definitions of the same thing; removals stay in the list as lines of their own."""
        if not a: return list(b)
        if not b: return list(a)
        out, plain = [], set()
        for n in (*a, *b):
            if n.key.startswith("-") or n.key not in plain: plain.add(n.key) if not n.key.startswith("-") else None; out.append(n); continue
            i = last(out, n.key)
            if last(out, "-" + n.key) > i: out.append(n); continue
            out[i] = with_(n, n.value or out[i].value, partial(out[i].children, n.children))
        return out
    def merge_files(paths):
        merged = {}
        for p in paths:
            seen = {}
            for top in miniyaml.load(p):
                if top.key.startswith("-"): seen.pop(top.key[1:], None); merged.pop(top.key[1:], None); continue
                prev = seen.get(top.key); seen[top.key] = top if prev is None else with_(prev, top.value or prev.value, partial(prev.children, top.children), prev)
            for k, top in seen.items():
                prev = merged.get(k); merged[k] = top if prev is None else with_(prev, top.value or prev.value, partial(prev.children, top.children), prev)
        return merged
    def resolve_children(self, nodes, lookup, stack, prefix, where):
        out = []
        for n in nodes:
            if inh(n.key):
                parent = self._resolve_generic(n.value, lookup, stack, prefix)
                for r in (parent.children if parent is not None else ()): into(self, out, r, lookup, stack, prefix, where)
            elif n.key.startswith("-"):
                k = n.key[1:]; keep = [x for x in out if x.key != k]
                if len(keep) == len(out): MISSING.append((where, n.key, str(n.file).replace("\\", "/").split("mods/cameo/")[-1], n.line))
                out[:] = keep
            else: into(self, out, n, lookup, stack, prefix, where)
        return out
    def into(self, out, n, lookup, stack, prefix, where):
        i = last(out, n.key); old = out[i] if i >= 0 else None; kids = partial(old.children, n.children) if old is not None else n.children
        if any(inh(c.key) or c.key.startswith("-") for c in kids): kids = resolve_children(self, kids, lookup, stack, prefix, where + "/" + n.key)
        new = with_(n, n.value or (old.value if old is not None else n.value), kids)
        if old is not None: out[i] = new
        else: out.append(new)
    def resolve(self, name, lookup, stack, cache_prefix=""):
        key = cache_prefix + name.lower()
        if key in self._resolve_cache: return self._resolve_cache[key]
        node = lookup(name)
        if node is None or name.lower() in stack: return None
        r = Node(node.key, node.value, resolve_children(self, node.children, lookup, (*stack, name.lower()), cache_prefix, name), node.file, node.line); self._resolve_cache[key] = r
        return r
    miniyaml.Ruleset._merge_files = staticmethod(merge_files); miniyaml.Ruleset._resolve_generic = resolve
    return miniyaml


if __name__ == "__main__" and len(sys.argv) > 2 and sys.argv[1] == "--run":
    s = pathlib.Path(sys.argv[2]).resolve(); sys.argv = [str(s), *sys.argv[3:]]; root = next(p for p in s.parents if (p / "tools/audit/miniyaml.py").exists())
    sys.dont_write_bytecode = True; sys.path[:0] = [str(s.parent), str(root / "tools/audit"), str(root / "tools/balance")]; patch(); runpy.run_path(str(s), run_name="__main__")
