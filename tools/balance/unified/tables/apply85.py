"""Step 9: put fix/rows85_fix.tsv into a unified_balance.tsv: a row that is there is replaced, the Cyclone's lock-on row is added; rows of units
the table does not have (Generals rows in 801's table) are left out.   py apply85.py TABLE.tsv [--conscript]
--conscript also sets the Conscript's factor to the one that keeps a volley on infantry as it was (82970, worked out by conscript_factor.py)."""
import pathlib, sys

from where import WORK
H = WORK / "fix"
t = pathlib.Path(sys.argv[1])
new = {tuple(l.split("\t")[1:3]): l for l in (H / "rows85_fix.tsv").read_text(encoding="utf-8").rstrip("\n").split("\n")}
if "--conscript" in sys.argv:
    k = ("ra1_soviets_ak47conscript_rifle", "Line infantry")
    new[k] = "\t".join(["W", k[0], k[1], "82970", "Small arms", "Bullet", "Line infantry"])
lines = t.read_text(encoding="utf-8").rstrip("\n").split("\n")
done = set()
for i, l in enumerate(lines):
    p = l.rstrip("\r").split("\t")
    if p[0] == "W" and tuple(p[1:3]) in new:
        lines[i] = new[tuple(p[1:3])] + ("\r" if l.endswith("\r") else ""); done.add(tuple(p[1:3]))
add = new.get(("cyclonerocketslockon", "Artillery"))
if add and ("cyclonerocketslockon", "Artillery") not in done:
    lines.append(add); done.add(("cyclonerocketslockon", "Artillery"))
t.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
print(len(done), "rows written,", len(new) - len(done), "not in this table")
