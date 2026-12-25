#!/usr/bin/env python3
"""Rebuilds the three generated files of the unified balance from inputs/ and the repository's history, and compares them byte for byte with 5a585fffe.

    python build.py --repo CHECKOUT --out FOLDER [--against COMMIT]

Runs tables/build.py and generals/build.py side by side (each compares its own checkpoints and says what differs), then joins the two results.
CHECKOUT is a clone with its history, FOLDER is new or empty. Python 3.12 with numpy and scipy, and git. Exit code 1 on any difference."""
import argparse, pathlib, subprocess, sys

H = pathlib.Path(__file__).resolve().parent
ap = argparse.ArgumentParser(); ap.add_argument("--repo", required=True, type=pathlib.Path); ap.add_argument("--out", required=True, type=pathlib.Path); ap.add_argument("--against", default="5a585fffe"); a = ap.parse_args()
R, O = a.repo.resolve(), a.out.resolve(); FLAGS = getattr(subprocess, "CREATE_NO_WINDOW", 0)
if O.exists() and any(O.iterdir()): sys.exit("--out is not empty")
O.mkdir(parents=True, exist_ok=True)
runs = {}
for part in ("tables", "generals"):
    log = open(O / f"{part}.log", "w", encoding="utf-8"); runs[part] = subprocess.Popen([sys.executable, "-B", "-X", "utf8", "-u", str(H / part / "build.py"), "--repo", str(R), "--out", str(O / part)], stdout=log, stderr=subprocess.STDOUT, creationflags=FLAGS)
bad = 0
for part, p in runs.items():
    code = p.wait(timeout=3600); print(f"---- {part} (exit {code})\n" + (O / f"{part}.log").read_text(encoding="utf-8").rstrip()); bad += code != 0
if bad: sys.exit("a part did not come out as recorded")

RULES, GENERALS = "mods/cameo/rules", "mods/cameo/ContentPacks/Generals/yaml/unified_balance.yaml"
want = lambda path: subprocess.run(["git", "-C", str(R), "show", f"{a.against}:{path}"], capture_output=True, check=True, creationflags=FLAGS).stdout
mine = O / "tables/checkpoints/3122f6b98" / RULES; pack = O / "generals/938eb078e"
table = (mine / "unified_balance.tsv").read_text(encoding="utf-8").splitlines(); known = {tuple(l.split("\t")[:3 if l.startswith("W") else 2]) for l in table}
rows = [l for l in (pack / "unified_balance.tsv").read_text(encoding="utf-8").splitlines() if tuple(l.split("\t")[:3 if l.startswith("W") else 2]) not in known]
table[-1:-1] = rows  # the Generals rows stand before the last row, which the first part got later
final = {f"{RULES}/unified_balance.tsv": ("\n".join(table) + "\n").encode(), f"{RULES}/unified_balance.yaml": (mine / "unified_balance.yaml").read_bytes(), GENERALS: (pack / "unified_balance.yaml").read_bytes()}
print(f"---- the finished files against {a.against}")
for path, made in final.items():
    f = O / "final" / path; f.parent.mkdir(parents=True, exist_ok=True); f.write_bytes(made); same = made == want(path); bad += not same
    print(f"{path}: {'identical, byte for byte' if same else 'DIFFERENT'} ({len(made)} bytes)")
sys.exit(1 if bad else 0)
