"""Shared helpers of the Generals steps: the repository's history, a tree of one commit, the table's rows."""
import csv, pathlib, shutil, subprocess, sys

HERE = pathlib.Path(__file__).resolve().parent
INPUTS = HERE.parent / "inputs"
TSV = "mods/cameo/rules/unified_balance.tsv"
YAML = "mods/cameo/ContentPacks/Generals/yaml/unified_balance.yaml"
KEEP = (".yaml", ".yml", ".ftl", ".py", ".json", ".config", ".csv", ".tsv", ".txt", ".lua")
NOWINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def git(repo, *args, data=None):
    return subprocess.run(["git", "-C", str(repo), *args], input=data, capture_output=True, check=True, timeout=120, creationflags=NOWINDOW).stdout


def show(repo, commit, path):
    return git(repo, "show", f"{commit}:{path}").decode("utf-8-sig")


def tree(repo, commit, dest):
    """the text files of mods/cameo and tools at one commit, written below dest; the engine's common rules are linked from the checkout"""
    dest = pathlib.Path(dest)
    if (dest / ".commit").is_file() and (dest / ".commit").read_text() == commit:
        return dest
    want = []
    for line in git(repo, "ls-tree", "-r", "-z", "--full-tree", commit, "--", "mods/cameo", "tools").split(b"\0"):
        if line:
            meta, path = line.split(b"\t", 1)
            name = path.decode("utf-8")
            if name.lower().endswith(KEEP):
                want.append((meta.split()[2].decode(), name))
    out = git(repo, "cat-file", "--batch", data="".join(sha + "\n" for sha, _n in want).encode())
    at = 0
    for _sha, name in want:
        end = out.index(b"\n", at)
        size = int(out[at:end].split()[2])
        target = dest / name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(out[end + 1:end + 1 + size])
        at = end + size + 2
    (dest / ".commit").write_text(commit)
    return dest


def lines(text):
    return text.replace("\r\n", "\n").rstrip("\n").split("\n")


def key(line):
    """U rows by actor, W rows by weapon and attacker class, every other line by itself"""
    p = line.split("\t")
    return tuple(p[:2]) if p[0] == "U" else tuple(p[:3]) if p[0] == "W" else (line,)


def append_rows(table_text, rows):
    """rows that are already there are replaced; the new ones go at the end"""
    new = {key(r) for r in rows}
    return "\n".join([l for l in lines(table_text) if not (l[:1] in "UW" and key(l) in new)] + rows) + "\n"


def change_rows(table_text, changes):
    """changes: (old line, new line) pairs. The old line must be there; it is replaced where it stands."""
    out = lines(table_text)
    at = {l: i for i, l in enumerate(out)}
    for old, new in changes:
        assert old in at, f"the row to be changed is not there: {old!r}"
        out[at[old]] = new
    return "\n".join(out) + "\n"


def inventory(tree_dir, dest):
    """the inventory the formula's run on Generals used: the other factions' (inputs/inventory_upstream_only) plus the Generals rows
    (inputs/inventory), cut to the actors this tree has; returns the folder"""
    sys.path[:0] = [str(HERE / "tools"), str(pathlib.Path(tree_dir) / "tools" / "audit"), str(pathlib.Path(tree_dir) / "tools" / "balance")]
    import engine_rules
    engine_rules.patch()
    from cameo_model import Model
    have = {n.lower() for n in Model(pathlib.Path(tree_dir)).rs.actors}
    dest = pathlib.Path(dest)
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)
    rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
    for f in sorted((INPUTS / "inventory").glob("*.csv")):
        other = INPUTS / "inventory_upstream_only" / f.name
        theirs = rd(f)
        rows = rd(other) if other.is_file() else theirs
        k = "weapon" if f.stem == "weapon_profile" else "id"
        if other.is_file() and rows and k in rows[0]:
            known = {r[k].lower() for r in rows}
            new = [r for r in theirs if r[k].lower() not in known]
            if f.stem != "weapon_profile":
                new = [r for r in new if (r.get("costed for") or r.get("sides") or r.get("side") or "") in ("usa", "china", "gla")]
            rows = rows + new
        columns = list(rows[0])
        if f.stem == "three_words":                    # the Generals words are the ones the formula's run on Generals gave (data/words.csv)
            own = {r["id"].lower(): r for r in rd(HERE / "data" / "words.csv")}
            yes = next(r["complete"] for r in rows if r["complete"])
            for r in rows:
                w = own.get(r["id"].lower())
                if w:
                    r.update({c: w[c] for c in ("weight", "unit type", "class group")})
                    r["complete"] = yes if all(w[c] for c in ("weight", "unit type", "class group")) else ""
        if rows and "id" in rows[0]:
            rows = [r for r in rows if r["id"].lower() in have]
        with open(dest / f.name, "w", newline="", encoding="utf-8-sig") as h:
            w = csv.DictWriter(h, columns, extrasaction="ignore")
            w.writeheader()
            w.writerows(rows)
    return dest
