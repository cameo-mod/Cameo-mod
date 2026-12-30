"""The Generals buildings by the building price rules, with the Generals kept out of every middle figure. Writes buildings.csv."""
import csv, os, pathlib, shutil, subprocess, sys
H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; W = H / "work"; OUT = H / "out"; TREE = (pathlib.Path(__import__("os").environ.get("GENERALS_TREE") or B / "generals_checkout")); SIDES = ("usa", "china", "gla")
GEN = pathlib.Path(sys.argv[sys.argv.index("--ground-from") + 1]) if "--ground-from" in sys.argv else B / "runs" / "second" / "invG"; TOOLS = B / "formula" / "tools"; os.environ["PYTHONDONTWRITEBYTECODE"] = "1"
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
def wr(f, rows, cols):
    with open(f, "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, cols, extrasaction="ignore"); z.writeheader(); z.writerows(rows)
def run(args, log, cwd=B):
    with open(W / log, "w", encoding="utf-8") as h: r = subprocess.run([sys.executable, "-B", *map(str, args)], cwd=cwd, stdout=h, stderr=subprocess.STDOUT, timeout=900, creationflags=subprocess.CREATE_NO_WINDOW)
    t = (W / log).read_text(encoding="utf-8", errors="replace")
    if r.returncode: print(log, "FAILED\n", t[-2500:]); sys.exit(1)
    return t
D = W / "bld"
if D.exists(): shutil.rmtree(D)
shutil.copytree(B / "formula" / "buildings", D, ignore=shutil.ignore_patterns("inv_*", "__pycache__"))
P = D / "prod"
# the production tables with Generals in them
inv = W / "prod_inv"
if inv.exists(): shutil.rmtree(inv)
shutil.copytree(W / "inv", inv)
for name, key, side_col in (("strength", "id", "side"), ("sides", "side", "side")):
    mine, theirs = rd(inv / f"{name}.csv"), rd(GEN / f"{name}.csv"); have = {r[key] for r in mine}
    wr(inv / f"{name}.csv", mine + [r for r in theirs if r[key] not in have and (r.get("side") or r.get("costed for")) in SIDES], list(mine[0]))
run([TOOLS / "production.py", "--root", TREE, "--inventory", inv], "bld_production.log")
for f in ("buildings", "units", "production", "production_sides", "strength", "unit_profile", "sides"):
    if (inv / f"{f}.csv").exists(): shutil.copy(inv / f"{f}.csv", P / f"{f}.csv")
wr(P / "sides.csv", [r for r in rd(inv / "sides.csv") if r["side"] not in SIDES], list(rd(inv / "sides.csv")[0]))       # `loaded`: the middles come from these
wr(D / "economy_sides.csv", rd(inv / "sides.csv"), list(rd(inv / "sides.csv")[0]))


def patch(f, pairs):
    s = f.read_text(encoding="utf-8")
    for old, new in pairs:
        assert s.count(old) == 1, (f.name, old); s = s.replace(old, new)
    f.write_text(s, encoding="utf-8")


patch(D / "traits.py", [("H=pathlib.Path(__file__).resolve().parent; B_=H.parents[2]; R=B_/'master_checkout'", f"H=pathlib.Path(__file__).resolve().parent; B_=pathlib.Path(r'{B}'); R=pathlib.Path(r'{TREE}')")])
p = (D / "price.py").read_text(encoding="utf-8")
p = p.replace("H=pathlib.Path(__file__).resolve().parent; B_=H.parents[2]; I=B_/'Inventory'", f"H=pathlib.Path(__file__).resolve().parent; B_=pathlib.Path(r'{B}'); I=B_/'Inventory'; GEN={SIDES!r}")
p = p.replace("g={'__file__':str(H/'economy.py')}; R=B_/'master_checkout'", f"g={{'__file__':str(H/'economy.py')}}; R=pathlib.Path(r'{TREE}')")
p = p[:p.index("# ---- inventories for the two minute models")].replace("wr(H.parent/'building_prices.csv',rows)", f"wr(pathlib.Path(r'{OUT}')/'buildings_all.csv',rows)")
(D / "price.py").write_text(p, encoding="utf-8")
patch(D / "price.py", [("    if r['side'] in loaded: lanes[r['producer']]", "    if r['side'] in loaded or r['side'] in GEN: lanes[r['producer']]"),
                       ("    if funcs(i) or len(k)>1 or price_of(i)<=0: continue", "    if funcs(i) or len(k)>1 or price_of(i)<=0 or pside.get(i) in GEN: continue"),
                       ("    if i in done or t['what']!='building' or i not in B or B[i]['costed for'] not in loaded: continue", "    if i in done or t['what']!='building' or i not in B or B[i]['costed for'] not in loaded|set(GEN): continue"),
                       ("    if u['costed for'] not in loaded: continue", "    if u['costed for'] not in loaded|set(GEN): continue")])
run([D / "traits.py"], "bld_traits.log", cwd=D)
log = run([D / "price.py"], "bld_price.log", cwd=D)
print("\n".join(l for l in log.split("\n") if l.startswith(("middles", "yardsticks")))[:700])
pub = {r["id"]: r for r in rd(B / "formula" / "buildings" / "building_prices.csv")}; got = {r["id"]: r for r in rd(OUT / "buildings_all.csv") if r["side"] not in SIDES}
both = [i for i in pub if i in got]; off = [(i, pub[i]["new price"], got[i]["new price"]) for i in both if pub[i]["new price"] != got[i]["new price"]]
print("loaded sides against the published building prices:", len(both), "of", len(pub), "rows,", len(off), "differ", off[:5])
rows = [r for r in rd(OUT / "buildings_all.csv") if r["side"] in SIDES]
# the game multiplies some tags; the number to write is new price over the multiplier
sys.path[:0] = [str(TOOLS), str(TREE / "tools" / "audit"), str(TREE / "tools" / "balance")]; sys.dont_write_bytecode = True
import engine_rules; engine_rules.patch()
from cameo_model import Model
rs = Model(TREE).rs
for r in rows:
    m = 1.0; a = rs.resolve(r["id"].lower())
    for c in (a.children if a is not None else []):
        if c.key.split("@")[0] == "ProductionCostMultiplier" and not c.get("RequiresCondition") and not c.get("Prerequisites"): m *= float(c.get("Multiplier")) / 100
    r["multiplier"] = round(m, 3); r["new tag"] = int(round(float(r["new price"]) / m / 10) * 10) if r["new price"] else ""
print("Generals buildings with a price multiplier:", [(r["id"], r["multiplier"]) for r in rows if r["multiplier"] != 1])
wr(OUT / "buildings.csv", rows, list(rows[0])); (OUT / "buildings_all.csv").unlink()
print(len(rows), "Generals rows;", sum(r["new price"] not in ("", r["price today"]) for r in rows), "change price;", {k: sum(r["kind"].startswith(k) for r in rows) for k in ("production", "power", "refinery", "money", "harvester", "construction")})
