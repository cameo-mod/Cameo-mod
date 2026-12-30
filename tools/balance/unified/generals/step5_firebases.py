"""The two Fire Bases the computer players build with soldiers inside are the Fire Base: they take its health, its self-heal step and its damage factor.
py step5_firebases.py TABLE.tsv GENERALS_YAML"""
import pathlib, sys

table, yaml = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
COPIES, ORIGINAL = ("usa_firebase_e1", "usa_firebase_e3"), "usa_firebase"

rows = table.read_text(encoding="utf-8").split("\n")
factor = next(l.split("\t")[7] for l in rows if l.startswith(f"U\t{ORIGINAL}\t"))
for i, l in enumerate(rows):
    p = l.split("\t")
    if p[0] == "U" and p[1] in COPIES:
        rows[i] = "\t".join(p[:7] + [factor])
table.write_text("\n".join(rows), encoding="utf-8", newline="\n")

lines = yaml.read_text(encoding="utf-8").split("\n")


def block(actor):
    at = lines.index(f"{actor}:")
    end = next((i for i in range(at + 1, len(lines)) if lines[i] and not lines[i].startswith("\t")), len(lines))
    return range(at + 1, end)


take = {lines[i].split(":")[0]: lines[i] for i in block(ORIGINAL) if lines[i].split(":")[0] in ("\t\tHP", "\t\tStep")}
assert len(take) == 2, f"the Fire Base has no health and step line: {take}"
for actor in COPIES:
    for i in block(actor):
        name = lines[i].split(":")[0]
        if name in take:
            lines[i] = take[name]
yaml.write_text("\n".join(lines), encoding="utf-8", newline="\n")
print("the two copies follow the Fire Base")
