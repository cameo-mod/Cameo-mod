"""Rebuild the Generals rows of mods/cameo/rules/unified_balance.tsv and the file mods/cameo/ContentPacks/Generals/yaml/unified_balance.yaml,
checkpoint by checkpoint, from the files in tools/balance/unified and the repository's own history.

    py build.py --repo CHECKOUT --out FOLDER

CHECKOUT is any clone that has the history; FOLDER is new or empty. For each checkpoint the two files are built from their state before it, then
compared with the checkpoint's. Prints "identical" or the number of differing lines; exits 1 on a difference that expected.txt does not list.
The numbers in STEPS.md say what each step reads and where its values come from. Needs Python 3.11 or newer with numpy and scipy, and git."""
import argparse, collections, pathlib, subprocess, sys, time

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.dont_write_bytecode = True
import common as c  # noqa: E402

ap = argparse.ArgumentParser()
ap.add_argument("--repo", required=True, type=pathlib.Path)
ap.add_argument("--out", required=True, type=pathlib.Path)
args = ap.parse_args()
REPO, OUT = args.repo.resolve(), args.out.resolve()
assert not OUT.exists() or not any(OUT.iterdir()), f"{OUT} is not empty"
(OUT / "logs").mkdir(parents=True, exist_ok=True)
FLAGS = getattr(subprocess, "CREATE_NO_WINDOW", 0) | getattr(subprocess, "BELOW_NORMAL_PRIORITY_CLASS", 0)


def run(script, *a, log=None):
    t = time.time()
    name = log or script.removesuffix(".py")
    with open(OUT / "logs" / f"{name}.log", "w", encoding="utf-8") as h:
        r = subprocess.run([sys.executable, "-B", "-X", "utf8", str(HERE / script), *map(str, a)], stdout=h, stderr=subprocess.STDOUT, timeout=1800, creationflags=FLAGS)
    if r.returncode:
        print((OUT / "logs" / f"{name}.log").read_text(encoding="utf-8", errors="replace")[-3000:])
        sys.exit(f"{script} failed")
    print(f"    {name} done in {time.time() - t:.0f} s", flush=True)


def tree(commit):
    return c.tree(REPO, commit, OUT / "trees" / commit)


def write(path, text):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8", newline="\n")
    return path


def start(folder, commit):
    """the two files as they were at a commit, written into a folder"""
    return write(folder / "unified_balance.tsv", c.show(REPO, commit, c.TSV)), write(folder / "unified_balance.yaml", c.show(REPO, commit, c.YAML))


def first_rows(folder):
    run("step1_rows.py", tree("3743ee6cd"), write(folder / "first_table.tsv", c.show(REPO, "a53ac77c1", c.TSV)), OUT / "step1")
    table = c.append_rows(c.show(REPO, "a53ac77c1", c.TSV), c.lines((OUT / "step1" / "generals_rows.tsv").read_text(encoding="utf-8")))
    run("step1_yaml.py", tree("3743ee6cd"), tree("a53ac77c1"), folder / "unified_balance.yaml")
    write(folder / "unified_balance.tsv", table)


def copies(folder):
    run("step2_census.py", tree("8aa1d6704"), OUT / "step2")
    run("step2_rows.py", tree("8aa1d6704"), OUT / "step2", OUT / "step1" / "added_rows.csv")
    table, yaml = start(folder, "906885f17")
    run("step2_apply.py", OUT / "step2", table, yaml)
    run("step2_clustermine.py", table)


def merge_rows(folder):
    table, _yaml = start(folder, "607eb5546")
    run("apply_rows.py", HERE / "data" / "rows_merge.txt", table, log="step3_merge_rows")


def upgrade_rows(folder):
    table, _yaml = start(folder, "7ae017002")
    run("apply_rows.py", HERE / "data" / "rows_upgrades.txt", table, log="step4_upgrade_rows")


def garrison(folder):
    table, yaml = start(folder, "f90e60528")
    run("apply_rows.py", HERE / "data" / "rows_garrison.txt", table, log="step5_garrison_rows")
    run("step5_firebases.py", table, yaml)


def nothing(folder):
    start(folder, "3e59cc545")


# (checkpoint, its step, whether only the Generals rows of the table are compared: the other rows there come from other work)
CHECKPOINTS = (("90d660ff8", first_rows, False), ("607eb5546", copies, False), ("8d9d90a3d", merge_rows, True), ("7cdb11af0", upgrade_rows, True),
               ("3e59cc545", garrison, False), ("938eb078e", nothing, True))
# a Generals row: in the finished table of the second pull request and not in the first pull request's table it was merged with
GENERALS = {c.key(l) for l in c.lines(c.show(REPO, "938eb078e", c.TSV))} - {c.key(l) for l in c.lines(c.show(REPO, "7085bbb85", c.TSV))}
EXPECTED = {}
for line in c.lines((HERE / "expected.txt").read_text(encoding="utf-8")):
    if line and not line.startswith("#"):
        checkpoint, name, number = line.split()[:3]
        EXPECTED[checkpoint, name] = int(number)


def differ(built, want, only=None):
    b, w = c.lines(built), c.lines(want)
    if only is not None:
        b, w = [l for l in b if c.key(l) in only], [l for l in w if c.key(l) in only]
    if b == w:
        return 0, f"identical ({len(w)} lines)"
    cb, cw = collections.Counter(b), collections.Counter(w)
    n = sum((cb - cw).values()) + sum((cw - cb).values())
    if n:
        return n, f"{n} lines differ"
    n = sum(x != y for x, y in zip(b, w))
    return n, f"the same lines in another order ({n} places differ)"


bad = 0
for checkpoint, step, generals_only in CHECKPOINTS:
    print(checkpoint, flush=True)
    folder = OUT / checkpoint
    folder.mkdir(parents=True)
    step(folder)
    for name, path, only in (("table", c.TSV, GENERALS if generals_only else None), ("price file", c.YAML, None)):
        built = folder / ("unified_balance.tsv" if name == "table" else "unified_balance.yaml")
        n, text = differ(built.read_text(encoding="utf-8"), c.show(REPO, checkpoint, path), only)
        listed = EXPECTED.get((checkpoint, name.replace(" ", "_")), 0)
        bad += n != listed
        print(f"  {name}{', Generals rows' if only else ''}: {text}{'' if not n else f' ({listed} of them listed)'}", flush=True)
print("all checkpoints as recorded" if not bad else f"{bad} file(s) differ from the record")
sys.exit(1 if bad else 0)
