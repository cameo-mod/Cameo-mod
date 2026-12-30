"""Which Generals weapons carry the extra armor row of the Generals warheads. Writes genversus.csv."""
import csv, pathlib, sys, collections
sys.dont_write_bytecode = True
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; R = (pathlib.Path(__import__("os").environ.get("GENERALS_TREE") or B / "generals_checkout"))
sys.path[:0] = [str(B / "formula" / "tools"), str(R / "tools/audit"), str(R / "tools/balance")]
import engine_rules; engine_rules.patch()
from cameo_model import Model
rs = Model(R).rs
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
names = sorted({r["weapon"] for r in rd(H / "out" / "weapon_entries.csv")})
rows = []
for n in names:
    w = rs.resolve_weapon(n)
    for c in w.children:
        if c.key.split("@")[0] != "Warhead": continue
        kind = str(c.value)
        if not any(k in kind for k in ("Damage", "Bunker", "HistoricBonus")): continue
        gv = next((x for x in c.children if x.key == "GenVersus"), None)
        vals = [int(x.value) for x in gv.children] if gv else []
        rows.append({"weapon": n, "warhead": c.key, "kind": kind, "damage": c.get("Damage") or "", "rows": len(vals), "rows not 100": sum(v != 100 for v in vals), "lowest": min(vals) if vals else "", "highest": max(vals) if vals else ""})
with open(H / "out" / "genversus.csv", "w", newline="", encoding="utf-8-sig") as f:
    z = csv.DictWriter(f, list(rows[0])); z.writeheader(); z.writerows(rows)
print(len(names), "weapons with table entries;", len({r["weapon"] for r in rows if r["rows not 100"]}), "with a GenVersus row that is not 100;", sum(1 for r in rows if r["rows not 100"]), "warheads")
print(collections.Counter(r["kind"] for r in rows))
print(collections.Counter(r["kind"] for r in rows if r["rows not 100"]))
for r in [r for r in rows if r["rows not 100"]][:40]: print(r["weapon"], r["kind"], r["damage"], r["rows not 100"], r["lowest"], r["highest"])
