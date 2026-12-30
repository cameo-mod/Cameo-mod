"""Step 2c: put step 2b's rows and the copies' values into the two files.   py step2_apply.py OUT TABLE.tsv GENERALS_YAML
OUT is step 2b's folder; the two files are changed where they are."""
import csv, pathlib, shutil, sys

H = pathlib.Path(sys.argv[1]).resolve()


def table(path):
    new = (H / "generals_rows_step2.tsv").read_text(encoding="utf-8").rstrip("\n").split("\n")
    key = lambda l: tuple(l.split("\t")[:2 if l.startswith("U") else 3])
    keys = {key(l) for l in new}
    old = path.read_text(encoding="utf-8").rstrip("\n").split("\n")
    path.write_text("\n".join([l for l in old if not (l[:1] in "UW" and key(l) in keys)] + new) + "\n", encoding="utf-8", newline="\n")


def blocks(text):
    order, out, cur = [], {}, None
    for line in text.split("\n"):
        if line and not line.startswith(("\t", "#")):
            cur = line.rstrip().rstrip(":"); order.append(cur); out[cur] = []
        elif cur is None:
            order.append(None) if None not in order else None; out.setdefault(None, []).append(line)
        else:
            out[cur].append(line)
    return order, out


def yaml(path):
    order, theirs = blocks(path.read_text(encoding="utf-8-sig"))
    _o, mine = blocks((H / "unified_balance_copies.yaml").read_text(encoding="utf-8"))
    for name, lines in mine.items():
        if name is None:
            continue
        if name not in theirs:
            order.append(name); theirs[name] = [l for l in lines if l.strip()] + [""]
            continue
        have, trait = theirs[name], None
        for l in lines:
            if not l.strip():
                continue
            if not l.startswith("\t\t"):
                trait = l
                if trait not in have:
                    at = next((i for i in range(len(have) - 1, -1, -1) if have[i].strip()), -1) + 1
                    have.insert(at, trait)
                continue
            key = l.split(":")[0] + ":"
            i = have.index(trait) + 1
            while i < len(have) and have[i].startswith("\t\t") and not have[i].startswith(key):
                i += 1
            if i < len(have) and have[i].startswith(key):
                have[i] = l
            else:
                have.insert(i, l)
    out = list(theirs.get(None, []))
    for name in order:
        if name is not None:
            out += [f"{name}:", *theirs[name]]
    path.write_text("\n".join(out).rstrip("\n") + "\n", encoding="utf-8", newline="\n")


table(pathlib.Path(sys.argv[2])); yaml(pathlib.Path(sys.argv[3]))
print("applied")
