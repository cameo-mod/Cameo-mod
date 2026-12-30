"""Generals actors that can be built and damaged but have no words. Writes no_words.csv."""
import csv, pathlib, re, sys, collections
sys.dont_write_bytecode = True
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; R = (pathlib.Path(__import__("os").environ.get("GENERALS_TREE") or B / "generals_checkout"))
sys.path[:0] = [str(B / "formula" / "tools"), str(R / "tools/audit"), str(R / "tools/balance")]
import engine_rules; engine_rules.patch()
from cameo_model import Model
rs = Model(R).rs; low = {k.lower(): k for k in rs.actors}
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
have = {r["id"].lower() for r in rd(H / "out" / "words.csv")}
names = set()
for f in (R / "mods" / "cameo" / "ContentPacks" / "Generals").rglob("*.yaml"):
    for line in f.read_text(encoding="utf-8-sig").splitlines():
        m = re.match(r"^([A-Za-z][\w.\-]*):\s*(#.*)?$", line)
        if m and m.group(1).lower() in low: names.add(m.group(1).lower())
rows = []
for n in sorted(names - have):
    r = rs.resolve(low[n]); g = lambda t: next((c for c in r.children if c.key.split("@")[0] == t), None)
    h, b, v = g("GeneralsHealth") or g("Health"), g("Buildable"), g("Valued")
    if not (h and b and b.get("Queue")): continue
    pre = b.get("Prerequisites") or ""
    off = "~disabled" in pre or "comingsoon" in n or n.startswith("^")
    rows.append({"id": n, "queue": b.get("Queue"), "cost": v.get("Cost") if v else "", "health": h.get("HP"), "for bots only": "yes" if re.search(r"~\w*bot", pre) else "", "switched off": "yes" if off else "", "prerequisites": pre})
with open(H / "out" / "no_words.csv", "w", newline="", encoding="utf-8-sig") as f:
    z = csv.DictWriter(f, ["id", "queue", "cost", "health", "for bots only", "switched off", "prerequisites"]); z.writeheader(); z.writerows(rows)
print(len(names), "Generals actor names;", len(names & have), "have words;", len(rows), "buildable with health and no words;", sum(1 for r in rows if not r["for bots only"] and not r["switched off"]), "of them open to a player by their prerequisites")
for r in [r for r in rows if not r["for bots only"]][:60]: print(r["id"], r["cost"], r["switched off"], r["prerequisites"][:90])
