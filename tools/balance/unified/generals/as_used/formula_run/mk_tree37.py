"""Builds the tree for that run."""
import pathlib, shutil, subprocess
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; repo = B / "generals_checkout"; new = H / "tree"
shutil.copytree(B / "runs" / "first_tree", new)
KEEP = {".yaml", ".yml", ".ftl", ".py", ".json", ".config", ".csv", ".txt", ".lua"}
git = lambda *a: subprocess.run(["git", "-C", str(repo), *a], capture_output=True, timeout=90, check=True, creationflags=subprocess.CREATE_NO_WINDOW).stdout.decode("utf-8")
n = d = 0
for line in filter(None, git("diff", "--name-status", "--no-renames", "fe97fd01", "e916283f426e", "--", "mods").split("\n")):
    st, path = line.split("\t", 1)
    if pathlib.Path(path).suffix.lower() not in KEEP: continue
    if st == "D": (new / path).unlink(missing_ok=True); d += 1; continue
    (new / path).parent.mkdir(parents=True, exist_ok=True); shutil.copy2(repo / path, new / path); n += 1; print(st, path)
print("overlaid", n, "deleted", d)
