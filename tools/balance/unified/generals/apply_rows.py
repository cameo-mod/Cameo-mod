"""Put a recorded set of rows into a table.   py apply_rows.py DATA TABLE.tsv
DATA holds pairs of lines: "-<tab>row as it was" and "+<tab>row as it becomes". The old row must be in the table, or the run stops."""
import pathlib, sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import common  # noqa: E402

data, table = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
lines = [l for l in data.read_text(encoding="utf-8").replace("\r\n", "\n").split("\n") if l]
pairs = [(lines[i][2:], lines[i + 1][2:]) for i in range(0, len(lines), 2)]
assert all(lines[i].startswith("-\t") and lines[i + 1].startswith("+\t") for i in range(0, len(lines), 2)), "the data file is not in pairs"
table.write_text(common.change_rows(table.read_text(encoding="utf-8"), pairs), encoding="utf-8", newline="\n")
print(len(pairs), "rows written")
