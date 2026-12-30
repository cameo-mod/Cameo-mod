"""Builds the test tree of the first run on the Generals: the mod with the Generals content pack at one commit, text files only."""
import pathlib, shutil, subprocess
here = pathlib.Path(__file__).resolve().parent; base = here.parents[2]; old = base / "generals_checkout"; repo = base / "generals_checkout"; new = here / "tree"
KEEP = {".yaml", ".yml", ".ftl", ".py", ".json", ".config", ".csv", ".txt"}
n = 0
for top in ("mods", "tools", "docs/balance"):
    for p in (old / top).rglob("*"):
        if p.is_file() and p.suffix.lower() in KEEP and "__pycache__" not in p.parts:
            d = new / p.relative_to(old); d.parent.mkdir(parents=True, exist_ok=True); shutil.copy2(p, d); n += 1
shutil.copy2(old / "mod.config", new / "mod.config")
git = lambda *a: subprocess.run(["git", "-C", str(repo), *a], capture_output=True, timeout=60, check=True, creationflags=subprocess.CREATE_NO_WINDOW).stdout
changed = git("diff", "--name-status", "55640087", "fe97fd01").decode().split("\n")
for line in filter(None, changed):
    st, path = line.split("\t", 1)[0], line.split("\t")[-1]
    if st == "D": (new / path).unlink(missing_ok=True); continue
    (new / path).parent.mkdir(parents=True, exist_ok=True); (new / path).write_bytes(git("show", f"fe97fd01:{path}"))
    print("overlaid", st, path)
print("copied", n, "files")
