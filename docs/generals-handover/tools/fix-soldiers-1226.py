"""fix-soldiers-1226.py. The Generals soldiers in the original's own colors, each from a color table of his own, with his shadow on the ground. For the
#808 tree (underscore sheet names).

    GENERALS_ARCH=<tree> py -I -B tools/fix-soldiers-1226.py --check | --apply | --verify | --revert

It swaps the soldier sheets (roster/_work/art-1221/soldiers-row/sheets.tsv: name, sha1 before or "-" for a new sheet, sha1 after), adds one
rules file to each Generals faction pack (and one sequences file for soldiers who get a sheet set for the first time) and one line per file in that
pack's content.yaml. Built by tools/scratch/soldiers-row-build-1226.py. No file outside bits/generals and ContentPacks/Generals is written.
--revert takes out exactly that: the added files and lines go, the sheets come back from the backup --apply made. Live writes need SOLDIERS1226_LIVE_HOLD."""
import hashlib
import os
import pathlib
import sys

sys.dont_write_bytecode = True
P = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(P / "tools"))
import backup_key  # noqa: E402

LIVE = pathlib.Path(__import__("os").environ.get("CAMEO_REPO", "<set this: CAMEO_REPO>"))
WORK = pathlib.Path(os.environ.get("SOLDIERS1226_WORK") or P / "roster/_work/art-1221/soldiers-row")     # a row built aside until it is checked (12-26)
BITS = "mods/cameo/bits/generals"
PACK = "mods/cameo/ContentPacks/Generals"
HOLD = "SOLDIERS1226_LIVE_HOLD"
NAMES = {"Rules": "rules_soldier_looks_1226.yaml", "Sequences": "sequences_soldier_looks_1226.yaml"}


def sha(data):
    return hashlib.sha1(data).hexdigest()


def have(path):
    return sha(path.read_bytes()) if path.is_file() else "-"


def write(path, data):
    tmp = path.with_name(path.name + ".soldiers-tmp")
    tmp.write_bytes(data)
    os.replace(tmp, path)


def sheets():
    rows = [line.split("\t")[:3] for line in (WORK / "sheets.tsv").read_text(encoding="utf-8").splitlines() if line]
    if (not rows and not additions()) or len({r[0] for r in rows}) != len(rows):      # a row of settings alone (the Crusader gun point) has no sheets
        sys.exit("REFUSED: sheets.tsv is empty or names a file twice")
    return rows


def additions():
    """[(faction, section, staged file)]"""
    out = [(f.stem, "Rules", f) for f in sorted((WORK / "yaml").glob("*.yaml"))]
    out += [(f.stem, "Sequences", f) for f in sorted((WORK / "sequences").glob("*.yaml"))] if (WORK / "sequences").is_dir() else []
    return out


def line_of(faction, section):
    return "\tContentPacks|Generals/%s/yaml/%s" % (faction, NAMES[section])


def with_line(data, faction, section):
    """content.yaml with the file listed last in its section"""
    nl = b"\r\n" if b"\r\n" in data else b"\n"
    lines = data.split(nl)
    start = lines.index((section + ":").encode())
    end = start + 1
    while end < len(lines) and lines[end].startswith(b"\t"):
        end += 1
    lines.insert(end, line_of(faction, section).encode())
    return nl.join(lines)


def without_line(data, faction, section):
    nl = b"\r\n" if b"\r\n" in data else b"\n"
    lines = data.split(nl)
    lines.remove(line_of(faction, section).encode())
    return nl.join(lines)


def listed(tree, faction, section):
    data = (tree / PACK / faction / "content.yaml").read_bytes()
    return data.replace(b"\r\n", b"\n").split(b"\n").count(line_of(faction, section).encode())


def state(tree):
    """(number of parts not yet applied, applied, [the ones that are neither])"""
    before = after = 0
    other = []
    for name, old, new in sheets():
        x = have(tree / BITS / name)
        if x in old.split("|"):        # "a|b": the picture as #808 has it, or as an earlier request left it
            before += 1
        elif x == new:
            after += 1
        else:
            other.append(name)
    for faction, section, staged in additions():
        f = tree / PACK / faction / "yaml" / NAMES[section]
        n = listed(tree, faction, section)
        if not f.is_file() and n == 0:
            before += 1
        elif f.is_file() and f.read_bytes() == staged.read_bytes() and n == 1:
            after += 1
        else:
            other.append("%s/%s (listed %d times)" % (faction, NAMES[section], n))
    return before, after, other


def main():
    mode = sys.argv[1] if len(sys.argv) == 2 else ""
    if mode not in ("--check", "--apply", "--verify", "--revert"):
        sys.exit("usage: fix-soldiers-1226.py --check | --apply | --verify | --revert (tree: GENERALS_ARCH)")
    tree = pathlib.Path(os.environ.get("GENERALS_ARCH") or LIVE).resolve()
    if mode in ("--apply", "--revert") and tree == LIVE.resolve() and not os.environ.get(HOLD):
        sys.exit("REFUSED: a live write needs %s (the landing sets it)" % HOLD)
    before, after, other = state(tree)
    total = before + after + len(other)
    bk = backup_key.folder(WORK / "backup", tree)

    if mode == "--verify":
        ok = after == total
        print("verify %s: %d of %d parts in place%s" % ("PASS" if ok else "FAIL", after, total, "" if not other else "; neither old nor new: " + ", ".join(other[:6])))
        sys.exit(0 if ok else 1)

    if mode in ("--check", "--apply"):
        if other:
            print("%s FAIL: %d part(s) are neither the old nor the new one: %s" % (mode[2:].upper(), len(other), ", ".join(other[:8])))
            sys.exit(2)
        gone = [n for n, _, new in sheets() if have(WORK / "files" / n) != new]
        if gone:
            print("%s FAIL: staged sheet(s) differ from the list: %s" % (mode[2:].upper(), ", ".join(gone[:8])))
            sys.exit(2)
        if mode == "--check":
            print("CHECK: OK (--apply writes %d parts; %d already in place)" % (before, after))
            return
        if not before:
            print("already applied")
            return
        if after:
            sys.exit("REFUSED: %d parts are in and %d are not: a half state; --revert first" % (after, before))
        backup_key.fresh(bk)
        (bk / "files").mkdir(parents=True, exist_ok=True)
        originals = {}
        for name, old, _ in sheets():
            if old == "-":
                continue
            data = (tree / BITS / name).read_bytes()
            (bk / "files" / name).write_bytes(data)
            if have(bk / "files" / name) not in old.split("|"):
                sys.exit("REFUSED: backup of %s does not read back; nothing changed" % name)
            originals[name] = bk / "files" / name
        backup_key.record(bk, originals)
        try:
            for name, _, _ in sheets():
                write(tree / BITS / name, (WORK / "files" / name).read_bytes())
            for faction, section, staged in additions():
                write(tree / PACK / faction / "yaml" / NAMES[section], staged.read_bytes())
                content = tree / PACK / faction / "content.yaml"
                write(content, with_line(content.read_bytes(), faction, section))
        except BaseException:
            undo(tree, bk)
            backup_key.consume(bk)
            raise
        print("applied")
        return

    # --revert
    if not (bk / "files").is_dir():
        sys.exit("REFUSED: no backup for this tree")
    if other:
        sys.exit("REFUSED: %d part(s) were changed after --apply: %s" % (len(other), ", ".join(other[:8])))
    bad = [n for n, old, _ in sheets() if old != "-" and have(bk / "files" / n) not in old.split("|")]
    if bad:
        sys.exit("REFUSED: backup incomplete or changed: %s" % ", ".join(bad[:8]))
    undo(tree, bk)
    before, after, other = state(tree)
    backup_key.consume(bk)
    print("reverted; %d parts back as before: %s" % (before, after == 0 and not other))
    sys.exit(0 if after == 0 and not other else 1)


def undo(tree, bk):
    for faction, section, _ in additions():
        content = tree / PACK / faction / "content.yaml"
        if listed(tree, faction, section):
            write(content, without_line(content.read_bytes(), faction, section))
        f = tree / PACK / faction / "yaml" / NAMES[section]
        if f.is_file():
            f.unlink()
    for name, old, _ in sheets():
        if old == "-":
            (tree / BITS / name).unlink(missing_ok=True)
        elif have(tree / BITS / name) not in old.split("|"):
            write(tree / BITS / name, (bk / "files" / name).read_bytes())


if __name__ == "__main__":
    main()
