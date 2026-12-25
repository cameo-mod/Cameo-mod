"""Step 2b: rows for the armed Generals actors step 2a found, and the copies' price, health and repair steps.   py step2_rows.py TREE OUT ADDED_ROWS
Rows by the rule of step 1: a copy takes its original's words, class and factor, a plane sent by a power is a Scout aircraft like the other power
planes, a wreck takes its maker's; weapon factors fitted against today's damage. ADDED_ROWS is step 1's added_rows.csv.
Writes OUT/generals_rows_step2.tsv (rows to add or replace), unified_balance_copies.yaml, copies.csv, left_out.csv."""
import collections, csv, json, math, pathlib, re, runpy, shutil, sys

HERE = pathlib.Path(__file__).resolve().parent; TREE = pathlib.Path(sys.argv[1]).resolve(); H = pathlib.Path(sys.argv[2]).resolve(); T = HERE / "tools"
ADDED = pathlib.Path(sys.argv[3]).resolve()
sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding="utf-8")
sys.path[:0] = [str(T), str(TREE / "tools" / "audit"), str(TREE / "tools" / "balance")]
import engine_rules  # noqa: E402
miniyaml = engine_rules.patch()
from cameo_model import Model  # noqa: E402
rd = lambda f: list(csv.DictReader(open(f, encoding="utf-8-sig")))
base = lambda k: k.split("@")[0]
FULL = miniyaml.Ruleset.__dict__["_merge_files"].__func__
miniyaml.Ruleset._merge_files = staticmethod(lambda paths: FULL([p for p in paths if p.name != "unified_balance.yaml"]))
MINI = H / "inv"; MINI.mkdir(exist_ok=True)
HAVE = {n.lower() for n in Model(TREE).rs.actors}
for name in ("units", "buildings", "upgrades", "strength", "sides", "three_words", "doubled_damage"):
    rows = rd(HERE.parent / "inputs" / "inventory" / f"{name}.csv")
    if "id" in rows[0]:
        rows = [r for r in rows if r["id"].lower() in HAVE]
    with open(MINI / f"{name}.csv", "w", newline="", encoding="utf-8-sig") as h:
        w = csv.DictWriter(h, list(rows[0])); w.writeheader(); w.writerows(rows)
argv = sys.argv; sys.argv = ["side_strength.py", "--root", str(TREE), "--inventory", str(MINI)]
S = runpy.run_path(str(T / "side_strength.py"), run_name="side_strength"); sys.argv = argv
rs0 = S["rs"]                                              # today
miniyaml.Ruleset._merge_files = staticmethod(FULL)
rs1 = Model(TREE).rs                                       # with both balance files
LOW = {n.lower(): n for n in rs0.actors if not n.startswith("^")}
WL = {n.lower(): n for n in rs0.weapons if not n.startswith("^")}

tsv = (TREE / "mods" / "cameo" / "rules" / "unified_balance.tsv").read_text(encoding="utf-8").rstrip("\n").split("\n")
U = {p[1].lower(): p for p in (l.split("\t") for l in tsv) if p[0] == "U"}
W = {(p[1].lower(), p[2]): p for p in (l.split("\t") for l in tsv) if p[0] == "W"}
TT = {(p[1], p[2], p[3]): int(p[4]) for p in (l.split("\t") for l in tsv) if p[0] == "T"}
CENSUS = json.load(open(H / "census.json", encoding="utf-8"))


def num(x):
    try:
        return float(str(x).strip())
    except (TypeError, ValueError):
        return None


def values(rs, a):
    """price, health, health trait, fixed repair and heal values"""
    r = rs.resolve(LOW[a])
    v = r.child("Valued"); cost = num(v.get("Cost")) if v is not None else None
    ht = next((k for k in ("GeneralsHealth", "Health") if r.child(k) is not None and num(r.child(k).get("HP"))), None)
    hp = num(r.child(ht).get("HP")) if ht else None
    steps = {}
    for c in r.children:
        for key in ("HpPerStep", "Step", "RegenAmount"):
            if c.get(key) is not None and (key == "HpPerStep" or base(c.key) in ("ChangesHealth", "Shielded")) and num(c.get(key)):
                steps[c.key, key] = num(c.get(key))
    return cost, hp, ht, steps


def parents(a):
    out = []
    for c in rs0.actors[LOW[a]].children:
        if base(c.key) == "Inherits" and c.value and not str(c.value).startswith("^") and str(c.value).lower() in LOW:
            p = str(c.value).lower(); out += [p] + parents(p)
    return out


def armed_with(a):
    return sorted(str(c.get("Weapon")).lower() for c in rs0.resolve(LOW[a]).children if base(c.key) == "Armament" and c.get("Weapon"))


# ---- the reference targets of the fit: every unit and building with three words, once (fit_tables.py)
WORD = {r["id"]: r for r in rd(MINI / "three_words.csv")}; lower = S["lower"]
tg = collections.Counter()
for x in WORD.values():
    if not x["complete"]:
        continue
    s = S["state"](rs0.resolve(lower[x["id"].lower()]), frozenset(), x["group today"] == "aircraft")
    if s:
        tg[(x["weight"], x["unit type"], x["class group"], tuple(s["armor"]), s["targets"], s["maxhp"])] += 1.0
TG = list(tg.items())
TYPE = [("TankBuster", "Armor piercing"), ("CannonAP", "Armor piercing"), ("MissileAP", "Armor piercing"), ("Railgun", "Railgun"), ("CannonHE", "Explosive"), ("MissileHE", "Explosive"), ("Demolition", "Explosive"), ("Concussion", "Explosive"), ("Thermobaric", "Explosive"), ("MissileAA", "Fragmentation"), ("Flak", "Fragmentation"), ("Bullet", "Small arms"), ("Sniper", "Precision"), ("Arrow", "Piercing arrow"), ("Melee", "Blade and claw"),
        ("Laser", "Laser"), ("Plasma", "Plasma"), ("Tesla", "Tesla"), ("MissileTesla", "Tesla"), ("Storm", "Sonic"), ("Flame", "Fire"), ("Inferno", "Fire"), ("MissileFire", "Fire"), ("CannonFire", "Fire"), ("Chemical", "Chemical"), ("Toxic", "Chemical"), ("MissileChem", "Chemical"), ("CannonChem", "Chemical"), ("Cryo", "Cryo"), ("Magic", "Magic"), ("Nuclear", "Nuclear")]


def dist(v):
    s = str(v or "0")
    return float(s.split("c")[0]) * 1024 + float(s.split("c")[1]) if "c" in s else float(num(s) or 0)


def parts(n):
    """damage type and delivery, as fit_tables.parts reads them"""
    w = rs0.resolve_weapon(WL[n])
    main = max((c for c in w.children if c.key.startswith("Warhead") and str(c.value) in S["DAMAGE"] and "Percentage" not in str(c.value)), key=lambda c: num(c.get("Damage")) or 0, default=None)
    tag = main.key.split("@")[-1] if main is not None else ""
    fam = tag if any(tag.startswith(k) for k, _v in TYPE) else ""
    pj_ = w.child("Projectile"); pj = str(pj_.value) if pj_ is not None else ""
    rng, mrng = dist(w.get("Range")), dist(w.get("MinRange"))
    d = next((v for k, v in sorted(TYPE, key=lambda x: -len(x[0])) if fam.startswith(k)), "")
    beam = pj in ("LaserZap", "LaserZapCA", "Railgun", "LightningZap", "TeslaZap", "RadBeam", "KKNDLaser", "PlasmaBeam", "AreaBeam", "LinearPulse", "SpriteAthenaLaser")
    if not d:
        d = "Laser" if pj in ("LaserZap", "LaserZapCA", "KKNDLaser") else "Tesla" if pj in ("LightningZap", "TeslaZap") else "Plasma" if pj == "PlasmaBeam" else "Fire" if pj == "RadBeam" else "Armor piercing" if pj == "Missile" else "Blade and claw" if pj == "InstantHit" and rng < 2500 else "Small arms" if "InstantHit" in pj else "Explosive"
    if fam.startswith("Melee"): v = "Melee"
    elif pj == "GravityBomb": v = "Bomb"
    elif fam.startswith(("MissileAA", "Flak")): v = "Anti-air burst"
    elif pj in ("Missile", "NukeLaunch") or fam.startswith("Missile"): v = "Missile"
    elif beam: v = "Beam"
    elif d in ("Fire", "Chemical", "Cryo") and rng < 7000: v = "Spray"
    elif mrng > 0 and rng >= 9000 and d not in ("Small arms", "Precision") or fam.startswith("Demolition") or rng >= 11000 and d == "Explosive": v = "Artillery"
    elif d in ("Small arms", "Precision") or "InstantHit" in pj: v = "Bullet"
    else: v = "Cannon"
    return d, v


def hurts(n):
    w = S["weapon"](WL[n]); major, old = [], []
    if w:
        top = max((h[0] for h in w["heads"]), default=0)
        heads = [h for h in w["heads"] if (h[0] >= .5 * top if top else h[2])]
        for i, ((we, ty, g, ar, tt, mh), k) in enumerate(TG):
            if not (w["valid"] & tt) or w["invalid"] & tt:
                continue
            if not (S["hit"](w, (), tt, mh) > 0 and S["hit"](w, ar, tt, mh) > 0):
                continue
            old.append(i)
            if any(h[6] & tt and not h[7] & tt for h in heads):
                major.append(i)
    return major or old


def table_layer(d, v, row, i):
    we, ty, g = TG[i][0][:3]
    tys = ty.split(" + ")
    return (TT["0", d, we] * math.exp(sum(math.log(TT["1", v, t]) for t in tys) / len(tys)) * TT["2", row, g]) ** (1 / 3) / 100


def fit(n, d, v, row, idx):
    w = S["weapon"](WL[n]); total = sum(TG[i][1] for i in idx)
    return math.exp(sum(TG[i][1] * (math.log(S["hit"](w, TG[i][0][3], TG[i][0][4], TG[i][0][5]) / S["hit"](w, (), TG[i][0][4], TG[i][0][5])) - math.log(table_layer(d, v, row, i))) for i in idx) / total)


# ---- the rows
left = {}
for a in CENSUS["missing"]:
    if U.get(a):
        continue
    r = rs0.resolve(LOW[a]); b = r.child("Buildable"); pre = str(b.get("Prerequisites") or "") if b is not None else ""
    if a.startswith("gen_field"):
        left[a] = "a poison or radiation field nothing places (the weapons make their own clouds)"
    elif re.match(r"gla_hole\dx\d", a):
        left[a] = "base entry only inherited by the named holes, never placed"
    elif a in ("gla_crate", "usa_missile"):
        left[a] = "nothing spawns it"
    elif "comingsoon" in a:
        left[a] = f"placeholder, cannot be built (prerequisite {pre or 'none'})"
    elif a.startswith("a77base"):
        left[a] = "switched off (~disabled), not a copy of another unit, nothing spawns it"
NEWU = {}


def row_from(a, src, why):
    m = NEWU.get(src) or U[src]
    NEWU[a] = ["U", a, m[2], m[3], m[4], m[5], m[6], m[7]]
    REASON[a] = why


REASON = {}
for a, src in (("china_combatcycle", "gla_combatcycle"), ("china_ranger", "usa_ranger"), ("china_tunnelnetwork", "gla_tunnelnetwork"), ("china_neutronmine", "china_mine"),
               ("usa_biohazardtech", "usa_ranger"), ("usa_cargoplane_carpet", "usa_cargoplane"), ("usa_jetb52", "usa_cargoplane"), ("china_jetmignapalmstriker", "usa_cargoplane"),
               ("gla_cargoplane_paradrop", "usa_cargoplane"), ("usa_b52bomber_b52", "usa_cargoplane")):
    row_from(a, src, "power plane, words of the other power planes" if a in ("usa_jetb52", "china_jetmignapalmstriker") else "copy of " + src)
row_from("china_badger_husk", "china_jetmignapalmstriker", "wreck of china_jetmignapalmstriker")

# copies: every Generals actor that keeps today's price or health while its original changed, or is a copy by step 1's list of variants
variant_of = {r["actor"]: r["from"] for r in rd(ADDED) if r["rule"] == "variant"}
text = (TREE / "mods" / "cameo" / "ContentPacks" / "Generals" / "yaml" / "unified_balance.yaml").read_text(encoding="utf-8-sig")
in_yaml = {l.rstrip(":").strip().lower() for l in text.split("\n") if l and not l.startswith(("\t", "#"))}
changed = lambda a: values(rs0, a)[:2] != values(rs1, a)[:2]
copies, yaml_blocks = [], {}
round10 = lambda x: int(10 * round(x / 10))
for a in sorted(set(CENSUS["generals"]) & set(LOW)):
    if "comingsoon" in a or values(rs0, a)[0] is None:
        continue                                              # a placeholder hero, or not a thing with a price
    orig = next((p for p in parents(a) if p in LOW and (p in U or p in NEWU) and values(rs0, p)[0] is not None and "_bot" not in p and p not in variant_of), None) or (variant_of.get(a) if variant_of.get(a) in LOW else None)
    if not orig or not (a in variant_of or "_bot" in a or a.endswith("boss") or a in in_yaml and not changed(a)):
        continue
    c0, h0, ht, st0 = values(rs0, a); o0, oh0 = values(rs0, orig)[:2]; o1, oh1 = values(rs1, orig)[:2]; n0, nh, _t, st1 = values(rs1, a)
    same = (c0, h0) == (o0, oh0)
    tc = o1 if same else round10(c0 * o1 / o0) if o0 and c0 else c0
    th = oh1 if same else int(1000 * round(h0 * oh1 / oh0 / 1000)) if oh0 and h0 else h0
    block = []
    if tc != n0:
        block += ["\tValued:", f"\t\tCost: {int(tc)}"]
    if ht and th and th != nh:
        block += [f"\t{ht}:", f"\t\tHP: {int(th)}"]
    if ht and th and h0:
        div = 1000 if (NEWU.get(a) or U.get(a) or ["", "", "", ""])[3] == "Infantry" else 2500; heal = None; per = collections.defaultdict(list)
        ost1 = values(rs1, orig)[3]; local = rs0.actors[LOW[a]]
        for (trait, key), old in sorted(st0.items()):
            if same and (trait, key) in ost1:                 # the original's own step, as 802 has it
                new = ost1[trait, key]
            elif th == h0:
                new = old
            elif key == "HpPerStep":
                new = max(1, round(th / 20)) if old == round(h0 / 20) else round(old * th / h0)
            elif base(trait) == "ChangesHealth" and trait in ("ChangesHealth@SelfHealing", "ChangesHealth"):
                new = max(1, round(th / div)) if old == round(h0 / div) else round(old * th / h0); heal = (old, new)
            elif base(trait) == "ChangesHealth":              # heals from shared templates stay, only the unit's own follow
                mine = local.child(trait)
                new = round(old * th / h0) if mine is not None and mine.child("Step") is not None else old
            elif heal and old == 2 * heal[0]:
                new = 2 * heal[1]
            else:
                continue
            if new != st1.get((trait, key)):
                per[trait].append(f"\t\t{key}: {int(new)}")
        for trait, lines in per.items():
            block += [f"\t{trait}:", *lines]
    if block:
        yaml_blocks[LOW[a]] = block
    status = "fixed here" if block else "original unchanged" if not changed(orig) else "already has it"
    why = "" if same else f"differs today on purpose ({int(c0)} / {int(h0 or 0)} against {int(o0)} / {int(oh0 or 0)}), keeps that proportion"
    if armed_with(a) != armed_with(orig):
        why = (why + "; " if why else "") + "has weapons of its own"
    m, mo = NEWU.get(a) or U.get(a), NEWU.get(orig) or U.get(orig)
    if m and mo and m[7] != mo[7] and armed_with(a) == armed_with(orig):
        NEWU[a] = m[:7] + [mo[7]]; REASON[a] = f"copy: damage factor of {orig}"; why = (why + "; " if why else "") + f"damage factor {int(m[7]) / 1e6:g} becomes {int(mo[7]) / 1e6:g}"
    copies.append(dict(copy=a, original=orig, today=f"{int(c0)} / {int(h0 or 0)}", original_today=f"{int(o0)} / {int(oh0 or 0)}", original_new=f"{int(o1)} / {int(oh1 or 0)}",
                       copy_in_802=f"{int(n0 or 0)} / {int(nh or 0)}", copy_new=f"{int(tc)} / {int(th or 0)}", status=status, note=why))

# weapon entries: every damaging weapon of the new or changed rows, the two rows that lacked one, and the killer-credited ones for every class
damaging_of = {a: CENSUS["missing"][a]["missing_weapons"] for a in CENSUS["missing"]}
need = {}
for a, m in NEWU.items():
    for w in damaging_of.get(a, []):
        need.setdefault((w, m[6]), a)
for a in ("usa_ambulance", "usa_cargoplane_emp"):
    for w in damaging_of.get(a, []):
        need.setdefault((w, U[a][6]), a)
classes = sorted({p[6] for p in U.values()})
for w in CENSUS["killer_weapons"]:
    for atk in classes:
        if (w, atk) not in W:
            need.setdefault((w, atk), "killer")
NEWW, unfit = {}, []
for (w, atk), who in sorted(need.items()):
    if (w, atk) in W or w not in WL:
        continue
    other = next((p for (n, _a), p in W.items() if n == w), None)
    try:
        d, v = (other[4], other[5]) if other else parts(w)
        row = atk if ("2", atk, "Tank") in TT else "Defence"
        idx = hurts(w)
        if not idx:
            unfit.append((w, atk, who, "hurts nothing in the reference targets")); continue
        NEWW[w, atk] = ["W", w, atk, str(round(fit(w, d, v, row, idx) * 1e6)), d, v, row]
    except Exception as e:                                  # noqa: BLE001
        unfit.append((w, atk, who, f"the fit cannot read it: {type(e).__name__} {e}"))

(H / "generals_rows_step2.tsv").write_text("\n".join("\t".join(p) for p in [NEWU[a] for a in sorted(NEWU)] + [NEWW[k] for k in sorted(NEWW)]) + "\n", encoding="utf-8", newline="\n")
head = "# Copies take their original's new price, health and repair steps. Replaces the entries of the same name in\n# ContentPacks/Generals/yaml/unified_balance.yaml. Generated by step2_rows.py.\n"
(H / "unified_balance_copies.yaml").write_text(head + "".join(f"\n{n}:\n" + "\n".join(b) + "\n" for n, b in sorted(yaml_blocks.items()) if b), encoding="utf-8", newline="\n")
with open(H / "copies.csv", "w", newline="", encoding="utf-8-sig") as h:
    w_ = csv.DictWriter(h, list(copies[0])); w_.writeheader(); w_.writerows(copies)
with open(H / "left_out.csv", "w", newline="", encoding="utf-8-sig") as h:
    w_ = csv.writer(h); w_.writerow(["actor or weapon", "why"]); w_.writerows(sorted(left.items())); w_.writerows((f"{w} ({atk}, {who})", why) for w, atk, who, why in unfit)
changed_u = [a for a in NEWU if a in U]; new_u = [a for a in NEWU if a not in U]
missing_still = [a for a, r in CENSUS["missing"].items() if a not in NEWU and a not in left and not U.get(a)]
print("new U rows", len(new_u), "| changed U rows", len(changed_u), "| new W rows", len(NEWW), "| copies", len(copies), dict(collections.Counter(c["status"] for c in copies)), "| differing on purpose", sum("on purpose" in c["note"] or "own" in c["note"] for c in copies), "| left out", len(left), "| weapon entries not fitted", len(unfit))
print("still without a row and without a reason:", missing_still)
for c in copies:
    if c["status"] == "fixed here" or c["note"]:
        print(f"{c['copy']} <- {c['original']}: {c['copy_in_802']} -> {c['copy_new']} [{c['status']}] {c['note']}")
for x in unfit[:20]:
    print("unfit", x)
shutil.rmtree(MINI)
