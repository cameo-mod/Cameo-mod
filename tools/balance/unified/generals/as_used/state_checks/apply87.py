"""Puts rows into a unified_balance.tsv by weapon and attacker class; a row the table does not have is left out.

    apply87.py TABLE.tsv ROWS.tsv [MORE.tsv ...]"""
import pathlib, sys

t = pathlib.Path(sys.argv[1])
new = {tuple(l.split("\t")[1:3]): l for f in sys.argv[2:] for l in pathlib.Path(f).read_text(encoding="utf-8").split("\n") if l}
lines = t.read_text(encoding="utf-8").rstrip("\n").split("\n")
done = set()
for i, l in enumerate(lines):
    p = l.split("\t")
    if p[0] == "W" and tuple(p[1:3]) in new:
        lines[i] = new[tuple(p[1:3])]; done.add(tuple(p[1:3]))
t.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
print(len(done), "rows written,", len(new) - len(done), "not in this table")
