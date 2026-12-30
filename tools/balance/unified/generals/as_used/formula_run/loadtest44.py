"""Loads each Generals price file after the Generals rules in a scratch tree and compares the resolved values."""
import json, pathlib, sys
sys.dont_write_bytecode = True
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; T = H.parent / "head" / "tree"
sys.path[:0] = [str(B / "formula" / "tools"), str(T / "tools/audit"), str(T / "tools/balance")]
import engine_rules; engine_rules.patch()
from cameo_model import Model


def flat(node, path=""):
    for c in node.children:
        p = f"{path}{c.key}"
        yield p, None if c.value is None else str(c.value)
        yield from flat(c, p + "/")


def resolve_all():
    rs = Model(T).rs; out = {}
    for n in list(rs.actors):
        r = rs.resolve(n)
        if r is not None: out[n] = dict(flat(r))
    return out


# the Generals packs load after mod.yaml's own list, so the file goes last in the last pack's Rules
MOD = T / "mods" / "cameo" / "ContentPacks" / "Generals" / "USA" / "content.yaml"; original = MOD.read_bytes(); before = resolve_all(); result = {}
try:
    for label in ("careful", "complete"):
        y = (H / "out" / f"generals_{label}.yaml").read_text(encoding="utf-8")
        (T / "mods" / "cameo" / "rules" / "generals_balance.yaml").write_text(y, encoding="utf-8", newline="\n")
        text = original.decode("utf-8-sig").replace("\r\n", "\n"); lines = text.split("\n"); i = lines.index("Rules:") + 1
        while i < len(lines) and lines[i].startswith("\t"): i += 1
        lines.insert(i, "\tcameo|rules/generals_balance.yaml")
        MOD.write_text("\n".join(lines), encoding="utf-8", newline="\n")
        after = resolve_all()
        want = {}; actor = trait = None
        for l in y.split("\n"):
            if not l or l.startswith("#"): continue
            depth = len(l) - len(l.lstrip("\t")); key, _, val = l.strip().partition(":")
            if depth == 0: actor = key
            elif depth == 1: trait = key
            else: want[(actor, f"{trait}/{key}")] = val.strip()
        missed = [(a, p, v, after.get(a, {}).get(p)) for (a, p), v in want.items() if after.get(a, {}).get(p) != v]
        unwanted = [(a, p, before.get(a, {}).get(p), after.get(a, {}).get(p)) for a in set(before) | set(after) for p in set(before.get(a, {})) | set(after.get(a, {})) if before.get(a, {}).get(p) != after.get(a, {}).get(p) and (a, p) not in want]
        changed = sum(before.get(a, {}).get(p) != v for (a, p), v in want.items())
        result[label] = {"lines": len(want), "that change a value": changed, "not arriving": len(missed), "unintended": len(unwanted), "examples": (missed + unwanted)[:12]}
finally:
    MOD.write_bytes(original); (T / "mods" / "cameo" / "rules" / "generals_balance.yaml").unlink(missing_ok=True)
json.dump(result, open(H / "out" / "loadtest.json", "w", encoding="utf-8"), indent=1); print(json.dumps(result, indent=1))
