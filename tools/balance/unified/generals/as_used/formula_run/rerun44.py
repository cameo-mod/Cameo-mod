"""Runs the whole Generals run again on a given head of the pack: the outside test, then ground numbers, buildings, weapon entries,
the damage list, the checks and the files.

    rerun44.py [--check] [--tree FOLDER --head LABEL]"""
import ctypes, csv, datetime, os, pathlib, shutil, subprocess, sys, time
sys.dont_write_bytecode = True
H = pathlib.Path(__file__).resolve().parent; C = H.parent; B = C.parents[1]; repo = B / "generals_checkout"; nd = C / "head"; new = nd / "tree"
KEEP = {".yaml", ".yml", ".ftl", ".py", ".json", ".config", ".csv", ".txt", ".lua"}
git = lambda *a: subprocess.run(["git", "-C", str(repo), *a], capture_output=True, timeout=90, check=True, creationflags=subprocess.CREATE_NO_WINDOW).stdout.decode("utf-8")
k = ctypes.windll.kernel32; k.GetCurrentProcess.restype = ctypes.c_void_p; k.SetPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_uint]
assert k.SetPriorityClass(k.GetCurrentProcess(), subprocess.IDLE_PRIORITY_CLASS), "could not set idle priority"   # children inherit it
now = lambda: datetime.datetime.now().strftime("%H:%M:%S")
arg = lambda name: sys.argv[sys.argv.index(name) + 1] if name in sys.argv else None
folder = arg("--tree")
if folder:
    folder = pathlib.Path(folder).resolve(); mods = folder / "mods" if (folder / "mods").is_dir() else folder
    assert (mods / "cameo" / "mod.yaml").exists(), f"no cameo/mod.yaml under {mods}"
    head = arg("--head"); assert head, "--tree needs --head <label>"
else:
    head = git("rev-parse", "--short=12", "HEAD").strip()
print(f"[{now()}] head {head} from {folder or repo}", flush=True)
if nd.exists(): shutil.rmtree(nd)
shutil.copytree(C / "first_tree", new)           # the live snapshot the earlier outside tests used
n = d = 0
if folder:
    theirs = {p.relative_to(mods).as_posix().lower(): p for p in mods.rglob("*") if p.is_file() and p.suffix.lower() in KEEP}
    for p in [p for p in (new / "mods").rglob("*") if p.is_file() and p.suffix.lower() in KEEP]:
        if p.relative_to(new / "mods").as_posix().lower() not in theirs: p.unlink(); d += 1
    for p in theirs.values():
        to = new / "mods" / p.relative_to(mods)
        if to.exists() and to.read_bytes() == p.read_bytes(): continue
        to.parent.mkdir(parents=True, exist_ok=True); shutil.copyfile(p, to); n += 1
    os.environ["GENERALS_TREE"] = str(new); os.environ["GENERALS_HEAD"] = head
else:
    for line in filter(None, git("diff", "--name-status", "--no-renames", "fe97fd01", "HEAD", "--", "mods").split("\n")):
        st, path = line.split("\t", 1)
        if pathlib.Path(path).suffix.lower() not in KEEP: continue
        if st == "D": (new / path).unlink(missing_ok=True); d += 1; continue
        (new / path).parent.mkdir(parents=True, exist_ok=True); shutil.copy2(repo / path, new / path); n += 1
print(f"[{now()}] files laid over the tree {n}, removed {d}", flush=True)
# actors the earlier Generals inventory lists and this head no longer has would stop the outside test: they are dropped and named
sys.path[:0] = [str(B / "formula" / "tools"), str(new / "tools" / "audit")]
import engine_rules; engine_rules.patch()
from cameo_model import Model
have = {a.lower() for a in Model(new).rs.actors}
lost = sorted({r["id"] for f in ("units", "buildings", "upgrades") for r in csv.DictReader(open(C / "first" / "invG" / f"{f}.csv", encoding="utf-8-sig"))
               if (r.get("costed for") or r.get("sides") or "") in ("usa", "china", "gla") and r["id"].lower() not in have})
print(f"[{now()}] Generals ids gone on this head: {lost or 'none'}", flush=True)
src = (C / "generals37.py").read_text(encoding="utf-8")
assert src.count('runs/second_tree') == 1
mark = 'GONE = {"china_upgrade_radiationwarheads", "gla_upgrade_ksvkantimaterielrifle"}'; assert src.count(mark) == 1
src = src.replace(mark, mark + f" | set({lost!r})")
(nd / "formula_test.py").write_text(src.replace('runs/second_tree', 'runs/head_tree'), encoding="utf-8")
if "--check" in sys.argv: print("check only: tree and test script written to", nd); sys.exit()
if (H / "out").exists():
    shutil.rmtree(H / "out_previous", ignore_errors=True); shutil.copytree(H / "out", H / "out_previous")


def run(script, *args, secs):
    print(f"[{now()}] running {script.name}", *args, flush=True); t = time.time()
    subprocess.run([sys.executable, "-B", str(script), *map(str, args)], cwd=B, timeout=secs, check=True, creationflags=subprocess.CREATE_NO_WINDOW | subprocess.IDLE_PRIORITY_CLASS)
    print(f"[{now()}] done {script.name} in {(time.time() - t) / 60:.1f} min", flush=True)


run(nd / "formula_test.py", secs=14400)
run(H / "generals44.py", "--ground-from", nd / "gen", secs=7200)
run(H / "buildings44.py", "--ground-from", nd / "gen" / "invG", secs=1800)
run(H / "weapons44.py", "need", secs=900)
run(H / "cells44.py", "--ground-from", nd / "gen", secs=900)
run(H / "weapons44.py", "careful", "complete", secs=1800)
for f in ("genversus44.py", "head_check44.py", "emit44.py", "loadtest44.py"): run(H / f, secs=600)
if "--handoff" in sys.argv: run(H / "handoff44.py", secs=600)
else: print("Review sheets not touched: the new ones are in out; run again with --handoff, or run handoff44.py, to copy them over")
print(f"[{now()}] done for head {head}")
