"""Refits a state weapon's row under another delivery and lists who else fires each row proposed. Writes rows87.tsv and rows87_tidy.tsv."""
import collections, csv, math, pathlib, runpy, shutil, sys

H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; T = B / "formula" / "tools"; TREE = B / "generals_checkout"
sys.path.insert(0, str(H)); sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding="utf-8")
from check_states import Balance, check  # noqa: E402

bal = Balance(TREE)
import engine_rules  # noqa: E402
miniyaml = engine_rules.patch()
FULL = miniyaml.Ruleset.__dict__["_merge_files"].__func__
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
MINI = H / "inv"; MINI.mkdir(exist_ok=True)
for name in ("units", "buildings", "upgrades", "strength", "sides", "three_words", "doubled_damage"):
    rows = rd(B / "inventory" / f"{name}.csv")
    if "id" in rows[0]:
        rows = [r for r in rows if r["id"].lower() in bal.low]
    with open(MINI / f"{name}.csv", "w", newline="", encoding="utf-8-sig") as h:
        w = csv.DictWriter(h, list(rows[0])); w.writeheader(); w.writerows(rows)
miniyaml.Ruleset._merge_files = staticmethod(lambda paths: FULL([p for p in paths if p.name != "unified_balance.yaml"]))
argv = sys.argv; sys.argv = ["side_strength.py", "--root", str(TREE), "--inventory", str(MINI)]
S = runpy.run_path(str(T / "side_strength.py"), run_name="side_strength"); sys.argv = argv
miniyaml.Ruleset._merge_files = staticmethod(FULL)
rsb, lower = S["rs"], S["lower"]
tg = collections.Counter()
for x in rd(MINI / "three_words.csv"):
    if x["complete"]:
        s = S["state"](rsb.resolve(lower[x["id"].lower()]), frozenset(), x["group today"] == "aircraft")
        if s:
            tg[(x["weight"], x["unit type"], x["class group"], tuple(s["armor"]), s["targets"], s["maxhp"])] += 1.0
TG = list(tg.items())
LW = {n.lower(): n for n in rsb.weapons if not n.startswith("^")}


def hurts(n):
    w = S["weapon"](LW.get(n, n)); major, old = [], []
    top = max((h[0] for h in w["heads"]), default=0)
    hh = [h for h in w["heads"] if (h[0] >= .5 * top if top else h[2])]
    for i, ((we, ty, g, ar, tt, mh), k) in enumerate(TG):
        if not (w["valid"] & tt) or w["invalid"] & tt or not (S["hit"](w, (), tt, mh) > 0 and S["hit"](w, ar, tt, mh) > 0):
            continue
        old.append(i)
        if any(h[6] & tt and not h[7] & tt for h in hh):
            major.append(i)
    return major or old


def fit(n, delivery, row):
    w = S["weapon"](LW.get(n, n)); idx = hurts(n); total = sum(TG[i][1] for i in idx); out = 0.0
    for i in idx:
        we, ty, g, ar, tt, mh = TG[i][0]
        tys = ty.split(" + ")
        lay = (bal.TT["0", row["type"], we] * math.exp(sum(math.log(bal.TT["1", delivery, t]) for t in tys) / len(tys)) * bal.TT["2", row["row"], g]) ** (1 / 3) / 100
        out += TG[i][1] * (math.log(S["hit"](w, ar, tt, mh) / S["hit"](w, (), tt, mh)) - math.log(lay))
    return math.exp(out / total)


users = collections.defaultdict(set)
for u in sorted(set(bal.U) & set(bal.low)):
    atk = bal.U[u]["attacker"]; start = bal.active(u, bal.start_tokens(u))
    for wn in start:
        users[wn, atk].add(u)
    for _c, st, now, _g in bal.states(u):
        for wn in now:
            users[wn, atk].add(u + ("" if wn in start else " (state)"))

TARGETS = bal.targets()
print("== another delivery, factor fitted again; state over start per kind, today and with the balance")
for unit, wn, delivery, type_ in (("china_emperoroverlord", "china_gattlingturret", "Bullet", None), ("china_emperoroverlord", "china_gattlingturret", "Bullet", "Small arms"),
                                  ("china_helix", "china_gattlingturret_helixminigunweapon", "Bullet", "Small arms"), ("usa_firebase", "usa_rangermggarrison", "Bullet", "Small arms"),
                                  ("japan_japaneseflamethrower", "plasmaflamer", "Spray", None), ("usa_ranger", "usa_rangerflashbang", "Bullet", "Small arms")):
    atk = bal.U[unit]["attacker"]; row = dict(bal.W[wn, atk])
    start, state = next((st, now) for _c, st, now, _g in bal.states(unit) if wn in now)
    new_row = dict(row, delivery=delivery, type=type_ or row["type"])
    new_row["factor"] = fit(wn, delivery, new_row)
    res0 = bal.ratios(unit, start, state, TARGETS)
    res1 = bal.ratios(unit, start, state, TARGETS, {wn: new_row})
    print(f"   {wn} ({atk}) {row['type']}/{row['delivery']} {row['factor'] * 1e6:.0f} -> {new_row['type']}/{delivery} {new_row['factor'] * 1e6:.0f} | today {bal.overall(res0, 0):.2f} new {bal.overall(res0, 1):.2f} -> {bal.overall(res1, 1):.2f}"
          f" | {', '.join(f'{k} {a:.2f}: {b:.2f}>{res1[k][1]:.2f}' for k, (a, b) in res0.items())} | users {sorted(users[wn, atk])}")
print("== users of the rows proposed for the states weaker than the start")
for wn, atk in (("usa_rangerflashbang", "Line infantry"), ("gla_trooperrpgmissiletoxin_genarm", "Rocket infantry"), ("skyhawkplasmacannon", "Strike aircraft"),
                ("ra1_allies_rapierjumpjet_bomb_cryo", "Strike aircraft"), ("ra1_allies_rapierjumpjet_missile_cryo_aa", "Strike aircraft"), ("alliedtankdestroyercannoncryo", "Tank destroyer"), ("ra2120xmm_fire", "Tank")):
    print("  ", wn, atk, sorted(users.get((wn, atk), [])), "| row", round(bal.W[wn, atk]["factor"] * 1e6), bal.W[wn, atk]["type"], bal.W[wn, atk]["delivery"], bal.W[wn, atk]["row"])
print("== upgraded weapons still filed as cannon although the start's twin is a beam (same projectile and warheads): row that takes the twin's delivery")
twins = []
for f in check(bal)[2]:
    if f["problem"] == "another row than its twin" and f["kinds"].endswith("/Cannon") and "/Beam against" in f["kinds"] and (f["state"], bal.U[f["unit"]]["attacker"]) not in [t[:2] for t in twins]:
        twins.append((f["state"], bal.U[f["unit"]]["attacker"], f["unit"]))
tidy = []
for wn, atk, unit in twins:
    row = dict(bal.W[wn, atk]); new_row = dict(row, delivery="Beam"); new_row["factor"] = fit(wn, "Beam", new_row)
    start, state = next((st, now) for _c, st, now, _g in bal.states(unit) if wn in now)
    res0, res1 = bal.ratios(unit, start, state, TARGETS), bal.ratios(unit, start, state, TARGETS, {wn: new_row})
    line = "\t".join(["W", wn, atk, str(round(new_row["factor"] * 1e6)), new_row["type"], "Beam", new_row["row"]])
    tidy.append(line)
    print(f"   {line} | was {row['delivery']} {row['factor'] * 1e6:.0f} | {unit} today {bal.overall(res0, 0):.2f} new {bal.overall(res0, 1):.2f} -> {bal.overall(res1, 1):.2f} | users {sorted(users[wn, atk])}")
(H / "rows87_tidy.tsv").write_text("\n".join(tidy) + "\n", encoding="utf-8", newline="\n")
# the flamethrower's plasma upgrade takes its normal flame's delivery: into the rows for the states
atk = bal.U["japan_japaneseflamethrower"]["attacker"]; row = dict(bal.W["plasmaflamer", atk], delivery="Spray")
line = "\t".join(["W", "plasmaflamer", atk, str(round(fit("plasmaflamer", "Spray", row) * 1e6)), row["type"], "Spray", row["row"]])
rows = [l for l in (H / "rows87.tsv").read_text(encoding="utf-8").split("\n") if l and not l.startswith("W\tplasmaflamer\t")]
(H / "rows87.tsv").write_text("\n".join(rows + [line]) + "\n", encoding="utf-8", newline="\n")
shutil.rmtree(MINI)
