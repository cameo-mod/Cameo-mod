"""Step 2d: the cluster mine that pull request 800 added after step 2's rules takes the rows of the China minefield.
py step2_clustermine.py TABLE.tsv"""
import pathlib, sys

table = pathlib.Path(sys.argv[1])
rows = table.read_text(encoding="utf-8").rstrip("\n").split("\n")


def copy(line_start, old, new):
    hit = [l for l in rows if l.startswith(line_start)]
    assert len(hit) == 1, f"one row expected for {line_start!r}"
    return hit[0].replace(f"\t{old}\t", f"\t{new}\t", 1)


added = [copy("U\tchina_mine_minefield\t", "china_mine_minefield", "china_clustermine_1223"),
         copy("W\tchina_mineexplosive\tStructure\t", "china_mineexplosive", "generalsclustermineblast1223")]
assert not any(a.split("\t")[1] == l.split("\t")[1] for a in added for l in rows), "the cluster mine already has a row"
table.write_text("\n".join(rows + added) + "\n", encoding="utf-8", newline="\n")
print("2 rows added")
