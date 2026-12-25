"""Rebuild mods/cameo/rules/unified_balance.yaml and the non-Generals rows of unified_balance.tsv, and compare them with the commits that
wrote them: a365a22fc, 1151cf282 and 3122f6b98. The steps, their inputs and where the numbers come from: STEPS.md.

    py build.py --repo CHECKOUT --out FOLDER

CHECKOUT is a clone of the repository with its history; FOLDER must be empty or not exist. Needs Python 3.12 or newer with numpy and
scipy, and git on PATH. Reads only this folder, ../inputs and the history of CHECKOUT; writes only FOLDER. Takes a few minutes.
Exit code 1 if a file differs from its commit and the difference is not listed in EXPECTED."""
import argparse, difflib, os, pathlib, shutil, subprocess, sys, time

HERE = pathlib.Path(__file__).resolve().parent
TEXT = (".yaml", ".yml", ".ftl", ".config", ".tsv")
FILES = ("mods/cameo/rules/unified_balance.yaml", "mods/cameo/rules/unified_balance.tsv")
EXPECTED = {}  # (commit, file) -> number of differing lines; every entry is explained in STEPS.md
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)

ap = argparse.ArgumentParser()
ap.add_argument("--repo", required=True, type=pathlib.Path)
ap.add_argument("--out", required=True, type=pathlib.Path)
args = ap.parse_args()
REPO, OUT = args.repo.resolve(), args.out.resolve()
if OUT.exists() and any(OUT.iterdir()):
    sys.exit(f"--out is not empty: {OUT}")
WORK, TREES, LOGS = OUT / "work", OUT / "work" / "trees", OUT / "logs"
for d in (TREES, LOGS, WORK / "numbers"):
    d.mkdir(parents=True, exist_ok=True)
ENV = {**os.environ, "UNIFIED_WORK": str(WORK), "PYTHONDONTWRITEBYTECODE": "1", "PYTHONHASHSEED": "0", "PYTHONIOENCODING": "utf-8"}
T0 = time.time()


def git(*a, data=None):
    r = subprocess.run(["git", "-C", str(REPO), *a], input=data, capture_output=True, creationflags=NO_WINDOW, timeout=600)
    if r.returncode:
        sys.exit(f"git {' '.join(a[:3])}: {r.stderr.decode(errors='replace')[-800:]}")
    return r.stdout


def extract(commit, dest, keep):
    """The files of a commit that `keep` accepts, written below dest."""
    want = []
    for entry in git("ls-tree", "-r", "-z", commit, "--", "mods/cameo", "tools/audit", "tools/balance", "mod.config").split(b"\0"):
        if entry:
            meta, path = entry.split(b"\t", 1)
            path = path.decode("utf-8")
            if keep(path):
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


def rules_and_tools(path):
    return path.startswith("tools/") or path == "mod.config" or path.lower().endswith(TEXT)


def show(commit, path):
    return git("show", f"{commit}:{path}")


def lines(data):
    return data.replace(b"\r\n", b"\n").decode("utf-8-sig").split("\n")


def step(number, script, *a, timeout=900):
    t = time.time()
    r = subprocess.run([sys.executable, "-B", str(HERE / script), *map(str, a)], cwd=WORK, env=ENV, capture_output=True, text=True,
                       encoding="utf-8", errors="replace", timeout=timeout, creationflags=NO_WINDOW)
    log = LOGS / f"step{number}_{script[:-3]}.log"
    with open(log, "a", encoding="utf-8") as h:
        h.write(r.stdout + r.stderr)
    if r.returncode:
        print(f"step {number} {script} FAILED (exit {r.returncode}), log {log.name}:\n{(r.stdout + r.stderr)[-3000:]}")
        sys.exit(2)
    print(f"step {number} {script}: done in {time.time() - t:.0f} s", flush=True)
    return r.stdout


bad = []


def compare(commit, made):
    """made: {path in the repository: file to compare}"""
    out = OUT / "checkpoints" / commit
    for path, file in made.items():
        (out / path).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(file, out / path)
        a, b = lines(show(commit, path)), lines(file.read_bytes())
        n = sum(max(i2 - i1, j2 - j1) for op, i1, i2, j1, j2 in difflib.SequenceMatcher(None, a, b, autojunk=False).get_opcodes() if op != "equal")
        name = path.removeprefix("mods/cameo/")
        print(f"{commit}  {name}: " + ("identical" if n == 0 else f"{n} lines differ"), flush=True)
        if n != EXPECTED.get((commit, path), 0):
            bad.append((commit, name, n))


# ---- the rules each step was made against, from the history
extract("e87c9d17", TREES / "e87c9d17", rules_and_tools)  # the master of the first set
extract("af075ac07", TREES / "base", rules_and_tools)     # the branch before the balance (that master and three fixes)
extract("af075ac07", TREES / "repo", rules_and_tools)     # the same with the switch: the two hand-written lines of a365a22fc
for path in ("mods/cameo/mod.yaml", "mods/cameo/unified_balance_switch.yaml"):
    (TREES / "repo" / path).write_bytes(show("a365a22fc", path))
extract("2cc83929b", TREES / "2cc83929b", rules_and_tools)  # merged with master 9cba6a67
extract("607eb5546", TREES / "607eb5546", rules_and_tools)  # the tree step 8 read
old = TREES / "8aa1d670-files"
added = []
for entry in git("diff", "--name-status", "--no-renames", "8aa1d670", "607eb5546", "--", "mods/cameo").decode("utf-8").splitlines():
    status, path = entry.split("\t", 1)
    if path.endswith((".yaml", ".tsv")):
        if status == "A":
            added.append(path)
        else:
            (old / path).parent.mkdir(parents=True, exist_ok=True)
            (old / path).write_bytes(show("8aa1d670", path))
(TREES / "8aa1d670-files.added").write_text("\n".join(added) + "\n", encoding="utf-8")
print(f"rules taken from the history in {time.time() - T0:.0f} s", flush=True)

# ---- the first set, commit a365a22fc
NUMBERS = WORK / "numbers"
step(1, "overlay_make.py")
step(2, "census.py")
step(3, "fix_states.py")
step(5, "assemble.py", TREES / "repo")
step(4, "cargo_rule.py")
step(5, "assemble.py", TREES / "repo")
step(6, "heal.py")
step(5, "assemble.py", TREES / "repo")
compare("a365a22fc", {p: TREES / "repo" / p for p in FILES})

# ---- master 9cba6a67, commit 1151cf282 (the merge holds the files of a365a22fc; put the rebuilt ones there first)
for p in FILES:
    shutil.copyfile(TREES / "repo" / p, TREES / "2cc83929b" / p)
step(7, "follow_master.py")
compare("1151cf282", {p: TREES / "2cc83929b" / p for p in FILES})

# ---- the upgraded and elite weapons, commit 3122f6b98
step(8, "fixrows85.py")
out = step(8, "conscript_factor.py")
calculated = (WORK / "fix" / "conscript_factor.txt").read_text(encoding="utf-8").strip()
print(f"Conscript factor: calculated {calculated}, step 9 types 82970" + ("" if calculated == "82970" else " <- DIFFERENT"))
if calculated != "82970":
    bad.append(("3122f6b98", "Conscript factor", calculated))
final = WORK / "final"
final.mkdir()
for p in FILES:
    shutil.copyfile(TREES / "2cc83929b" / p, final / pathlib.Path(p).name)
step(9, "apply85.py", final / "unified_balance.tsv", "--conscript")
compare("3122f6b98", {p: final / pathlib.Path(p).name for p in FILES})

# ---- the table as it is now: the lines of step 9 are all in it, the rest are Generals rows (../generals)
now = lines(show("938eb078e", FILES[1]))
mine = lines((final / "unified_balance.tsv").read_bytes())
have = set(now)
missing = [l for l in mine if l not in have]
print(f"938eb078e  rules/unified_balance.tsv: {len(missing)} lines of step 9 are missing there; it has {len(now) - len(mine)} more lines (Generals)")

print(f"total {time.time() - T0:.0f} s;", "as expected" if not bad and not missing else f"NOT as expected: {bad} {missing[:3]}")
sys.exit(1 if bad or missing else 0)
