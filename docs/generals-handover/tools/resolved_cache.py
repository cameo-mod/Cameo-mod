"""resolved_cache.py. The engine's resolution of a tree's rules, weapons or sequences, kept on disk and reused while every input is byte for byte the
same. One resolution takes about 22 s here (657 files, 4604 actors); reading a kept one back takes about 2.5 s.

    import resolved_cache
    findings, actors = resolved_cache.resolved(tree, "rules", skip=(), extra=())      # like promotion_model_1221.resolved; actors = {name: node}

The key is the sha1 of: the section asked for, mod.yaml and every file it includes, EVERY file the manifest lists under Rules, Weapons and Sequences (path and content; a missing one counts as missing),
the extra files, the skip names, and the loader's own code (find-dangling-node-removals.py and the tree's miniyaml.py). A changed, added or removed input therefore gives a miss. It never compares dates.
For new tools and read-only readers. The upstream miniyaml.py is used as it is. Files: roster/_work/resolved-cache/ (scratch: delete at will); the newest 24 are kept.
RESOLVED_CACHE=off resolves every time."""
import hashlib
import os
import pathlib
import pickle
import re
import runpy
import sys

PROJECT = pathlib.Path(__file__).resolve().parents[1]
STORE = PROJECT / "roster/_work/resolved-cache"
SECTIONS = ("rules", "weapons", "sequences")
KEEP = 24
FORMAT = b"resolved-cache 1"
_engine = None


def engine(tree):
    global _engine
    if _engine is None:
        tools = pathlib.Path(tree) / "tools/audit"
        if (tools / "miniyaml.py").is_file() and str(tools) not in sys.path:
            sys.path.insert(0, str(tools))
        e = runpy.run_path(str(PROJECT / "tools/find-dangling-node-removals.py"), run_name="engine")
        import miniyaml
        _engine = (e, miniyaml)
    return _engine


def manifest_files(tree):
    """mod.yaml and every file it includes, read from their own Include: lines"""
    mod = pathlib.Path(tree) / "mods/cameo"
    seen, queue = [], [mod / "mod.yaml"]
    while queue:
        f = queue.pop(0)
        if f in seen:
            continue
        seen.append(f)
        if f.is_file():
            for m in re.finditer(r"^Include:\s*(\S+)\s*$", f.read_text(encoding="utf-8-sig", errors="replace"), re.M):
                queue.append(mod / m.group(1).split("|")[-1])
    return seen


def inputs(tree, section, skip, extra):
    """(the files the section resolves, in order; every file the key covers)"""
    _e, miniyaml = engine(tree)
    man = miniyaml.load_manifest(pathlib.Path(tree))
    listed = {s: [pathlib.Path(p) for p in getattr(man, s)] for s in SECTIONS}
    paths = [p for p in listed[section] if p.name not in skip] + [pathlib.Path(p) for p in extra]
    covered = manifest_files(tree) + [p for s in SECTIONS for p in listed[s]] + [pathlib.Path(p) for p in extra]
    return paths, covered


def key_of(tree, section, skip, extra):
    paths, covered = inputs(tree, section, skip, extra)
    h = hashlib.sha1(FORMAT)
    h.update(repr((section, sorted(skip), [str(p) for p in extra], [str(p) for p in paths])).encode("utf-8"))
    code = [PROJECT / "tools/find-dangling-node-removals.py", pathlib.Path(sys.modules["miniyaml"].__file__)]
    for p in code + covered:
        h.update(str(p).replace("\\", "/").encode("utf-8"))
        h.update(hashlib.sha1(p.read_bytes()).digest() if p.is_file() else b"missing")
    return h.hexdigest(), paths


def resolve(tree, paths):
    e, _m = engine(tree)
    built, _dupes = e["build_tree"](paths)
    findings, tops = e["resolve_all"](built)
    return findings, {n.key: n for n in tops}


def resolved(tree, section="rules", skip=(), extra=(), status=None):
    """(findings, {name: node}); status, when a list is given, gets "hit" or "miss" appended"""
    if section not in SECTIONS:
        raise ValueError("section is one of %s" % ", ".join(SECTIONS))
    if os.environ.get("RESOLVED_CACHE") == "off":
        paths, _ = inputs(tree, section, skip, extra)
        if status is not None:
            status.append("off")
        return resolve(tree, paths)
    key, paths = key_of(tree, section, skip, extra)
    f = STORE / (key + ".pickle")
    if f.is_file():
        try:
            out = pickle.loads(f.read_bytes())
            os.utime(f)
            if status is not None:
                status.append("hit")
            return out
        except Exception:       # a cut or unreadable file is a miss, never an answer
            pass
    out = resolve(tree, paths)
    STORE.mkdir(parents=True, exist_ok=True)
    tmp = STORE / ("%s.%d.tmp" % (key, os.getpid()))
    tmp.write_bytes(pickle.dumps(out, protocol=pickle.HIGHEST_PROTOCOL))
    os.replace(tmp, f)
    for old in sorted(STORE.glob("*.pickle"), key=lambda p: p.stat().st_mtime, reverse=True)[KEEP:]:
        old.unlink(missing_ok=True)
    if status is not None:
        status.append("miss")
    return out
