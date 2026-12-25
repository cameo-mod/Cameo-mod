"""Folders and small helpers of the run scripts."""
import os, pathlib, shutil, subprocess, sys
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; C = H.parent; T = B / "formula" / "tools"; F = B / "formula_results"; INV = B / "inventory" / "upstream_only"


def run(cwd, args, log, timeout, env=None):
    p = subprocess.run([sys.executable, "-u", *map(str, args)], cwd=cwd, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=timeout, creationflags=subprocess.CREATE_NO_WINDOW,
                       env=dict(os.environ, PYTHONDONTWRITEBYTECODE="1", PYTHONIOENCODING="utf-8", OPENBLAS_NUM_THREADS="4", **(env or {})))
    (H / log).write_text(p.stdout + p.stderr, encoding="utf-8")
    if p.returncode: raise SystemExit(f"STOPPED at {args[0]}, see {log}\n{p.stderr[-1500:]}")
    return p.stdout


def fresh(d):
    """an empty folder next to this file"""
    assert d.parent.resolve() == H or d.parent.parent.resolve() == H, d
    if d.exists(): shutil.rmtree(d)
    d.mkdir(parents=True); return d


def patch(path, pairs):
    s = path.read_text(encoding="utf-8")
    for a, b in pairs:
        assert s.count(a) == 1, f"{path.name}: the text to change is not there once: {a[:60]}"; s = s.replace(a, b)
    path.write_text(s, encoding="utf-8", newline="\n")
