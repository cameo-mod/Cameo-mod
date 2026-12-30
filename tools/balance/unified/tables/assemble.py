"""Step 5: the yaml and table of the numbers folder into a tree with the balance on: the yaml gets its header and the World entry, line ends
become LF.   py assemble.py TREE"""
import pathlib, re, sys
from where import NUMBERS
T = pathlib.Path(sys.argv[1]); N = NUMBERS
y = (N / "unified_balance.yaml").read_text(encoding="utf-8").replace("\r", ""); body = "\n".join(l for l in y.split("\n") if not l.startswith("#")).strip("\n")
assert not re.search(r"(?m)^World:", body), "World already there"
head = """# Unified balance: new prices, health and shields for every faction, and the damage tables that go with them.
# On because mod.yaml includes unified_balance_switch.yaml. Take that line out and the game is back on the old balance.
# Generated, complete set, Generals not included. What it is and how to change it: docs/design/UNIFIED_BALANCE.md

World:
	UnifiedBalanceTables:
		Table: cameo|rules/unified_balance.tsv

"""
(T / "mods/cameo/rules/unified_balance.yaml").write_text(head + body + "\n", encoding="utf-8", newline="\n")
(T / "mods/cameo/rules/unified_balance.tsv").write_bytes((N / "unified_balance.tsv").read_bytes().replace(b"\r", b""))
t = (T / "mods/cameo/rules/unified_balance.tsv").read_text(encoding="utf-8").split("\n"); print({k: sum(l.startswith(k + "\t") for l in t) for k in "UWTP"}, "price", y.count("Cost:"), "health", y.count("HP:"), "shield", y.count("RegenAmount:"))
