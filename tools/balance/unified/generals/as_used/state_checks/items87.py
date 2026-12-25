"""The most used starting weapons filed as cannon while their projectile is a missile, a laser or an instant hit: what the right
delivery would give. Writes rows87_start.tsv and cannon87.csv."""
import collections, csv, math, pathlib, runpy, shutil, sys

H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]; T = B / "formula" / "tools"; TREE = B / "generals_checkout"
sys.path.insert(0, str(H)); sys.stdout.reconfigure(encoding="utf-8")
from check_states import Balance, num  # noqa: E402

bal = Balance(TREE)
targets = bal.targets()
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
INV = {r["id"].lower(): r for r in rd(B / "inventory" / "units.csv") + rd(B / "inventory" / "buildings.csv")}


# ---- 2. the reference targets of the fit
MINI = H / "inv"; MINI.mkdir(exist_ok=True)
for name in ("units", "buildings", "upgrades", "strength", "sides", "three_words", "doubled_damage"):
    rows = rd(B / "inventory" / f"{name}.csv")
    if "id" in rows[0]:
        rows = [r for r in rows if r["id"].lower() in bal.low]
    with open(MINI / f"{name}.csv", "w", newline="", encoding="utf-8-sig") as h:
        w = csv.DictWriter(h, list(rows[0])); w.writeheader(); w.writerows(rows)
import miniyaml  # noqa: E402
FULL = miniyaml.Ruleset.__dict__["_merge_files"].__func__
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
BEAMS = ("LaserZap", "LaserZapCA", "Railgun", "LightningZap", "TeslaZap", "RadBeam", "KKNDLaser", "PlasmaBeam", "AreaBeam", "LinearPulse", "SpriteAthenaLaser")


def dist(v):
    s = str(v or "0")
    return float(s.split("c")[0]) * 1024 + float(s.split("c")[1]) if "c" in s else float(num(s))


def right_delivery(wn, dtype):
    """fit_tables.parts' delivery rule, from the weapon itself"""
    w = bal.rs.resolve_weapon(wn); tag = (bal.tags(wn) or ("",))[0]; pj = bal.projectile(wn)
    rng, mrng = dist(w.get("Range")), dist(w.get("MinRange"))
    if tag.startswith("Melee"):
        return "Melee"
    if pj == "GravityBomb":
        return "Bomb"
    if tag.startswith(("MissileAA", "Flak")):
        return "Anti-air burst"
    if pj in ("Missile", "NukeLaunch") or tag.startswith("Missile"):
        return "Missile"
    if pj in BEAMS:
        return "Beam"
    if dtype in ("Fire", "Chemical", "Cryo") and rng < 7000:
        return "Spray"
    if mrng > 0 and rng >= 9000 and dtype not in ("Small arms", "Precision") or tag.startswith("Demolition") or rng >= 11000 and dtype == "Explosive":
        return "Artillery"
    if dtype in ("Small arms", "Precision") or "InstantHit" in pj:
        return "Bullet"
    return "Cannon"


def table_layer(d, v, row, i):
    we, ty, g = TG[i][0][:3]
    tys = ty.split(" + ")
    return (bal.TT["0", d, we] * math.exp(sum(math.log(bal.TT["1", v, t]) for t in tys) / len(tys)) * bal.TT["2", row, g]) ** (1 / 3) / 100


def fit(wn, d, v, row):
    w = S["weapon"](LW.get(wn, wn))
    if not w:
        return None
    top = max((h[0] for h in w["heads"]), default=0)
    heads = [h for h in w["heads"] if (h[0] >= .5 * top if top else h[2])]
    major, old = [], []
    for i, ((we, ty, g, ar, tt, mh), k) in enumerate(TG):
        if not (w["valid"] & tt) or w["invalid"] & tt or not (S["hit"](w, (), tt, mh) > 0 and S["hit"](w, ar, tt, mh) > 0):
            continue
        old.append(i)
        if any(h[6] & tt and not h[7] & tt for h in heads):
            major.append(i)
    idx = major or old
    if not idx:
        return None
    return math.exp(sum(TG[i][1] * (math.log(S["hit"](w, TG[i][0][3], TG[i][0][4], TG[i][0][5]) / S["hit"](w, (), TG[i][0][4], TG[i][0][5])) - math.log(table_layer(d, v, row, i))) for i in idx) / sum(TG[i][1] for i in idx))


count = collections.defaultdict(set)
for a in set(bal.U) & set(bal.low):
    for w in bal.active(a, bal.start_tokens(a)):
        r = bal.W.get((w, bal.U[a]["attacker"]))
        if r and r["delivery"] == "Cannon" and bal.projectile(w) in ("Missile", "LaserZap", "LaserZapCA", "InstantHit", "InstantHitWithFakeBullets", "LightningZap", "TeslaZap"):
            count[w, bal.U[a]["attacker"]].add(a)
ground = [("ra1_soviets_rocketsoldier", {"Ground", "Infantry"}), ("ra1_allies_lighttank", {"Ground", "Vehicle"}), ("ra1_allies_mediumtank", {"Ground", "Vehicle"})]
air = [next(x for x in targets["Aircraft"] if bal.U[x[0]]["weight"] == w) for w in ("Light", "Medium", "Heavy")]
out, exact = [], {}
for (wn, atk), us in sorted(count.items(), key=lambda kv: (-len(kv[1]), kv[0])):
    if len(out) == 20:
        break
    row = bal.W[wn, atk]; v = right_delivery(wn, row["type"])
    if v == "Cannon":
        continue                                            # the rule itself says cannon: not misfiled
    f = fit(wn, row["type"], v, row["row"])
    if f is None:
        continue
    right = dict(row, delivery=v, factor=f)
    exact[wn] = f
    u = sorted(us)[0]; shots = bal.cycle(wn)[1]; fp = bal.firepower(u)
    ground_ok = any(valid & {"Ground"} for *_x, valid, _no in bal.heads(wn))
    three = ground if ground_ok else air
    pct = []
    for t, types in three:
        a_, b_ = bal.new(u, wn, t, types, shots, fp), bal.new(u, wn, t, types, shots, fp, right)
        pct.append(round(100 * a_ / b_) if a_ and b_ else "")
    main, best, shown = "", 0.0, {}
    for kind, picks in targets.items():                     # the main target: the kind today's armor rows favour
        d = []
        for t, types in picks:
            raw = sum(flat + pct * bal.hp(t) for flat, _v, pct, _p, _a, _g, ok, no in bal.heads(wn) if ok & types and not no & types)
            if raw:
                d.append(bal.today(wn, t, types) / raw)
        if len(d) >= len(picks) / 4:
            if sum(d) / len(d) > best:
                main, best = kind, sum(d) / len(d)
            both = [(bal.new(u, wn, t, types, shots, fp), bal.new(u, wn, t, types, shots, fp, right)) for t, types in picks]
            both = [(a_, b_) for a_, b_ in both if a_ and b_]
            if both:
                shown[kind] = f"{100 * math.exp(sum(math.log(a_ / b_) for a_, b_ in both) / len(both)):.0f}% (today's rows {100 * sum(d) / len(d):.0f})"
    print("   kinds", wn, shown)
    rs_ = [(bal.new(u, wn, t, types, shots, fp), bal.new(u, wn, t, types, shots, fp, right)) for t, types in targets[main]] if main else []
    rs_ = [(a_, b_) for a_, b_ in rs_ if a_ and b_]
    m = round(100 * math.exp(sum(math.log(a_ / b_) for a_, b_ in rs_) / len(rs_))) if rs_ else ""
    out.append({"weapon": wn, "attacker": atk, "units": len(us), "for example": u, "row now": f"{row['type']} / Cannon {row['factor']:g}", "right delivery": v, "factor fitted": round(f, 3),
                "light %": pct[0], "medium %": pct[1], "heavy %": pct[2], "targets": "ground" if ground_ok else "air", "main target": main, "main target %": m})
gross = [r for r in out if r["main target %"] != "" and abs(r["main target %"] - 100) > 30]      # over 30% off its main target
(H / "rows87_start.tsv").write_text("".join("\t".join(["W", r["weapon"], r["attacker"], str(round(exact[r["weapon"]] * 1e6)), bal.W[r["weapon"], r["attacker"]]["type"], r["right delivery"],
                                             bal.W[r["weapon"], r["attacker"]]["row"]]) + "\n" for r in gross), encoding="utf-8", newline="\n")
with open(H / "cannon87.csv", "w", newline="", encoding="utf-8-sig") as h:
    w = csv.DictWriter(h, list(out[0])); w.writeheader(); w.writerows(out)
print(f"== 2. {len(count)} starting rows filed as cannon with such a projectile; the 20 most used whose right delivery is another (now as % of right)")
for r in out:
    print("  ", " | ".join(str(v) for v in r.values()))
shutil.rmtree(MINI)
