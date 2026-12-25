"""Put a set of formula results on any commit: the rules of COMMIT, steps 1 to 6 of STEPS.md with the inputs of --inputs, the two files
written. No comparison with a checkpoint (that is build.py). Prints what had to be skipped.

    py fresh.py --repo CHECKOUT --commit COMMIT --inputs FOLDER --out FOLDER

--inputs is laid out like ../inputs: numbers/, tables.json and inventory_upstream_only/. --out must be empty or not exist; it gets
mods/cameo/rules/unified_balance.yaml and .tsv, skipped.json (the full lists) and logs/. COMMIT's rules are read with the balance
switched off, so a commit that already holds the balance files works too. The steps run unchanged on a copy of this folder below
--out; they look for the rules under the folder names build.py uses (e87c9d17, base, repo), here filled with COMMIT's rules."""
import argparse, csv, json, os, pathlib, re, shutil, subprocess, sys, time

HERE = pathlib.Path(__file__).resolve().parent
TEXT = (".yaml", ".yml", ".ftl", ".config", ".tsv")
FILES = ("mods/cameo/rules/unified_balance.yaml", "mods/cameo/rules/unified_balance.tsv")
SWITCH = "Include: unified_balance_switch.yaml"
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)

ap = argparse.ArgumentParser()
ap.add_argument("--repo", required=True, type=pathlib.Path)
ap.add_argument("--commit", required=True)
ap.add_argument("--inputs", required=True, type=pathlib.Path)
ap.add_argument("--out", required=True, type=pathlib.Path)
args = ap.parse_args()
REPO, OUT, INPUTS = args.repo.resolve(), args.out.resolve(), args.inputs.resolve()
if OUT.exists() and any(OUT.iterdir()):
    sys.exit(f"--out is not empty: {OUT}")
WORK, LOGS = OUT / "work", OUT / "logs"
TREES, RUN = WORK / "trees", WORK / "run"
for d in (TREES, LOGS, WORK / "numbers"):
    d.mkdir(parents=True, exist_ok=True)
shutil.copytree(HERE, RUN / "tables", ignore=shutil.ignore_patterns("__pycache__"))
for name in ("numbers", "inventory_upstream_only"):
    shutil.copytree(INPUTS / name, RUN / "inputs" / name)
shutil.copy2(INPUTS / "tables.json", RUN / "inputs" / "tables.json")
ENV = {**os.environ, "UNIFIED_WORK": str(WORK), "PYTHONDONTWRITEBYTECODE": "1", "PYTHONHASHSEED": "0", "PYTHONIOENCODING": "utf-8"}
T0 = time.time()


def git(*a, data=None):
    r = subprocess.run(["git", "-C", str(REPO), *a], input=data, capture_output=True, creationflags=NO_WINDOW, timeout=600)
    if r.returncode:
        sys.exit(f"git {' '.join(a[:3])}: {r.stderr.decode(errors='replace')[-800:]}")
    return r.stdout


def extract(commit, dest):
    """The rules and tools of a commit (the text files the steps read), written below dest."""
    want = []
    for entry in git("ls-tree", "-r", "-z", commit, "--", "mods/cameo", "tools/audit", "tools/balance", "mod.config").split(b"\0"):
        if entry:
            meta, path = entry.split(b"\t", 1)
            path = path.decode("utf-8")
            if path.startswith("tools/") or path == "mod.config" or path.lower().endswith(TEXT):
                want.append((meta.split()[2], path))
    blobs = git("cat-file", "--batch", data=b"".join(sha + b"\n" for sha, _p in want))
    at = 0
    for _sha, path in want:
        end = blobs.index(b"\n", at)
        size = int(blobs[at:end].split()[2])
        target = dest / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(blobs[end + 1:end + 1 + size])
        at = end + 2 + size


def step(number, script, *a, timeout=1200):
    t = time.time()
    r = subprocess.run([sys.executable, "-B", str(RUN / "tables" / script), *map(str, a)], cwd=WORK, env=ENV, capture_output=True, text=True,
                       encoding="utf-8", errors="replace", timeout=timeout, creationflags=NO_WINDOW)
    with open(LOGS / f"step{number}_{script[:-3]}.log", "a", encoding="utf-8") as h:
        h.write(r.stdout + r.stderr)
    if r.returncode:
        print(f"step {number} {script} FAILED (exit {r.returncode}):\n{(r.stdout + r.stderr)[-3000:]}")
        sys.exit(2)
    print(f"step {number} {script}: done in {time.time() - t:.0f} s", flush=True)


# ---- the rules of COMMIT with the balance off, and a copy with it on for steps 4 to 6
extract(args.commit, TREES / "base")
mod = TREES / "base" / "mods" / "cameo" / "mod.yaml"
text = mod.read_text(encoding="utf-8-sig").replace("\r\n", "\n")
mod.write_text(re.sub(rf"(?m)^{re.escape(SWITCH)}[ \t]*\n", "", text), encoding="utf-8", newline="\n")
shutil.copytree(TREES / "base", TREES / "e87c9d17")  # the folder steps 1 to 3 read
shutil.copytree(TREES / "base", TREES / "repo")
mod = TREES / "repo" / "mods" / "cameo" / "mod.yaml"
lines = mod.read_text(encoding="utf-8").split("\n")
after = next(i for i in range(lines.index("Rules:") + 1, len(lines)) if re.match(r"[A-Za-z]", lines[i]))  # the next section
lines.insert(after, SWITCH)
mod.write_text("\n".join(lines), encoding="utf-8", newline="\n")
(TREES / "repo" / "mods" / "cameo" / "unified_balance_switch.yaml").write_text("Rules:\n\tcameo|rules/unified_balance.yaml\n", encoding="utf-8", newline="\n")
print(f"rules of {args.commit} taken from the history in {time.time() - T0:.0f} s", flush=True)

# ---- what the rules have; rows of the inventory copy for units that are gone are taken out before the steps (the fit looks every one up)
code = """import json, pathlib, sys
R = pathlib.Path('.').resolve(); sys.path[:0] = [sys.argv[1], str(R / 'tools/audit'), str(R / 'tools/balance')]
import engine_rules; engine_rules.patch()
from cameo_model import Model
rs = Model(R).rs; actors = [n for n in rs.actors if not n.startswith('^')]; built = []
for n in actors:
    r = rs.resolve(n); b = r.child('Buildable') if r is not None else None
    if b is not None and b.get('Queue') and '~disabled' not in str(b.get('Prerequisites') or ''): built.append(n.lower())
print('JSON' + json.dumps({'actors': [n.lower() for n in actors], 'weapons': [n.lower() for n in rs.weapons], 'buildable': built}))"""
r = subprocess.run([sys.executable, "-B", "-c", code, str(RUN / "tables")], cwd=TREES / "base", env=ENV, capture_output=True, text=True,
                   encoding="utf-8", timeout=600, creationflags=NO_WINDOW)
if "JSON" not in r.stdout:
    sys.exit(f"the rules of {args.commit} could not be read:\n{r.stderr[-2000:]}")
have = json.loads(r.stdout.split("JSON", 1)[1])
actors, weapons, buildable = set(have["actors"]), set(have["weapons"]), set(have["buildable"])
gone = set()
for name in ("units", "buildings", "upgrades", "three_words"):
    f = RUN / "inputs" / "inventory_upstream_only" / f"{name}.csv"
    with open(f, encoding="utf-8-sig", newline="") as h:
        rows = list(csv.DictReader(h))
    keep = [x for x in rows if x["id"].lower() in actors]
    gone |= {x["id"].lower() for x in rows if x["id"].lower() not in actors}
    if len(keep) != len(rows):
        with open(f, "w", encoding="utf-8-sig", newline="") as h:
            w = csv.DictWriter(h, list(rows[0]))
            w.writeheader()
            w.writerows(keep)

# ---- steps 1 to 6
step(1, "overlay_make.py")
step(2, "census.py")
step(3, "fix_states.py")
step(5, "assemble.py", TREES / "repo")
step(4, "cargo_rule.py")
step(5, "assemble.py", TREES / "repo")
step(6, "heal.py")
step(5, "assemble.py", TREES / "repo")
for path in FILES:
    (OUT / path).parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(TREES / "repo" / path, OUT / path)

# ---- what was skipped
compare = json.loads((WORK / "numbers" / "compare.json").read_text(encoding="utf-8"))
census = json.loads((WORK / "numbers" / "census.json").read_text(encoding="utf-8"))
tables = json.loads((RUN / "inputs" / "tables.json").read_text(encoding="utf-8"))
gone |= {str(i).lower() for i, why in compare["skipped"] if why in ("no such actor", "words but no such actor")}
other = [(i, why) for i, why in compare["skipped"] if why not in ("no such actor", "words but no such actor")]
stale = sorted({k.split(" | ")[0] for k in tables["weapons"] if k.split(" | ")[0].lower() not in weapons})
fighters = census["actors with a damaging weapon and no row"]
with open(WORK / "numbers" / "added_rows.csv", encoding="utf-8-sig", newline="") as h:
    stand_ins = [[x["actor"], x["rule"], x["from"]] for x in csv.DictReader(h) if x["actor"] in buildable]
listed = {
    "buildable units without words in the inputs that took another actor's row by the rules of step 2": stand_ins,
    "units in the inputs that the rules no longer have": sorted(gone),
    "weapons in tables.json that the rules no longer have": stale,
    "buildable actors with a damaging weapon and no row": [[a, w] for a, w in fighters if a in buildable],
    "other actors with a damaging weapon and no row (wrecks, map props, spawned parts)": [[a, w] for a, w in fighters if a not in buildable],
    "weapons without a row for the class that fires them": [[w, c, u, why] for w, c, u, why in census["weapon pairs left"]],
    "values the steps could not place": other + [[a, k, f"wanted {v}, got {g}"] for a, k, v, g in compare["missed"]],
}
(OUT / "skipped.json").write_text(json.dumps(listed, indent=1), encoding="utf-8")
print("written:", ", ".join(FILES))
for title, items in listed.items():
    show = items if not title.startswith("other actors") else []
    print(f"{title}: {len(items)}")
    for x in show[:40]:
        print("   ", " | ".join(map(str, x)) if isinstance(x, (list, tuple)) else x)
    if len(show) > 40:
        print(f"    and {len(show) - 40} more in skipped.json")
print(f"total {time.time() - T0:.0f} s")
