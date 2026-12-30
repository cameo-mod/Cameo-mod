#!/usr/bin/env python3
"""Inventory of everything a player can build, research or unlock in Cameo, with what it takes to get it.

Read-only on the game tree. Reuses upstream's own resolver, extractor output and price functions:
  tools/audit/miniyaml.py, cameo_model.py            resolved rules, faction rosters
  tools/balance/extract_stats.py --output-dir DIR    raw and derived ledgers (run first, see README)
  tools/balance/check_band.py, fit_class.py, tier_chain.py, class_membership.py   class price, building chain

What it adds, because upstream's ledgers do not carry it:
  - GeneralsHealth (the Generals pack removes Health, so upstream's ledger has no HP for those actors)
  - path cost: every building AND every paid research an item needs first, cheapest provider of each token
  - upgrade effects: which actors an upgrade changes, on which trait, by how much
  - economy actors, support powers, and actors no ledger covers

Usage: py build_inventory.py --root TREE --ledgers LEDGER_DIR --out OUT_DIR
"""
import argparse
import collections
import csv
import json
import pathlib
import re
import sys

ap = argparse.ArgumentParser()
ap.add_argument("--root", required=True, type=pathlib.Path)
ap.add_argument("--ledgers", required=True, type=pathlib.Path)
ap.add_argument("--out", required=True, type=pathlib.Path)
args = ap.parse_args()
ROOT = args.root.resolve()
sys.dont_write_bytecode = True
sys.stdout.reconfigure(encoding="utf-8")
sys.path[:0] = [str(ROOT / "tools/audit"), str(ROOT / "tools/balance")]
import check_band  # noqa: E402
import class_membership  # noqa: E402
import tier_chain  # noqa: E402
import engine_rules; engine_rules.patch()  # noqa: E402,E702  read the rules as the engine does
from cameo_model import Model  # noqa: E402

TICKS_PER_SECOND = 25  # engine default game speed (40 ms a tick)
DEFAULT_DURATION_MODIFIER = 60  # BuildableInfo.BuildDurationModifier, checked by --self-check in README
WORD = re.compile(r"(!?)\s*~?\s*(!?)\s*([A-Za-z_][\w.\-]*)")


def fnum(v):
    try:
        return float(str(v).split(",")[0].strip())
    except (TypeError, ValueError):
        return None


def tidy(v):
    f = fnum(v) if not isinstance(v, float) else v
    if f is None:
        return None
    return int(f) if f == int(f) else round(f, 2)


def base(key):
    return key.split("@")[0]


def tokens(expr):
    """[(token, positive)] of a prerequisite list or a condition expression."""
    out = []
    for neg1, neg2, name in WORD.findall(str(expr or "").split("#")[0]):
        if name.lower() not in ("true", "false"):
            out.append((name.lower(), not (neg1 or neg2)))
    return out


model = Model(ROOT)
rs = model.rs
names = [a for a in rs.actors if not a.startswith(("^", "$", "-"))]
res = {}
for a in names:
    try:
        r = rs.resolve(a)
    except Exception as e:  # recorded, never dropped silently
        print("UNRESOLVED", a, e)
        r = None
    if r is not None:
        res[a] = r
lower = {a.lower(): a for a in res}

fluent = {}
for f in (ROOT / "mods/cameo").rglob("*.ftl"):
    cur = None
    for line in f.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        m = re.match(r"^([A-Za-z][\w\-]*)\s*=\s*(.*)$", line)
        if m:
            cur = m.group(1)
            if m.group(2):
                fluent[cur] = m.group(2).strip()
            continue
        m = re.match(r"^\s+\.([\w\-]+)\s*=\s*(.*)$", line)
        if m and cur:
            fluent[f"{cur}.{m.group(1)}"] = m.group(2).strip()

# ---- ledgers ---------------------------------------------------------------
ledger, derived = {}, {}
for f in sorted(args.ledgers.glob("*.json")):
    for sec, rows in json.loads(f.read_text(encoding="utf-8")).get("sections", {}).items():
        for a, u in rows.items():
            ledger[a] = (f.stem, sec, u)
for f in sorted((args.ledgers / "derived").glob("*.json")):
    for sec, rows in json.loads(f.read_text(encoding="utf-8")).get("sections", {}).items():
        for a, u in rows.items():
            derived[a] = u or {}

# ---- factions --------------------------------------------------------------
sides = [f.internal for f in model.real_factions() if f.selectable]
# generals-bossgenerals is an off-by-default lobby option; boss-only items are listed separately.
lobby = frozenset(model.lobby_tokens()) - {"generals-bossgenerals", "disabled"}


def provided(a, side, boss=False):
    """Tokens an owned actor grants this side. Upstream's Model ignores ProvidesPrerequisite.Factions, which hands every
    side the USA/China/GLA selection tokens; this honours it."""
    out = {a.lower()}
    for c in res[a].children:
        if base(c.key) == "ProvidesPrerequisite":
            only = [x.strip().lower() for x in (c.get("Factions") or "").split(",") if x.strip()]
            if only and side.lower() not in only:
                continue
            if not boss and "chose-china-boss" in (c.get("RequiresCondition") or "").replace("!chose-china-boss", ""):
                continue
            out.add((c.get("Prerequisite") or a).strip().lower())
        elif base(c.key) == "ProvidesTeamProxyActor" and lower.get((c.get("Actor") or "").lower()):
            out |= provided(lower[c.get("Actor").lower()], side, boss)
    return out


def closure(side, boss=False):
    """(owned at the start, tokens at the start, everything obtainable)"""
    owned, toks = set(), set(provided("Player" if "Player" in res else "player", side, boss)) - {"player"}

    def own(name):
        a = lower.get(name.lower())
        if a is None or a in owned:
            return
        owned.add(a)
        toks.update(provided(a, side, boss))
        for x in model._expansions(res[a]):
            own(x)

    for x in model.starting_actors(side):
        own(x)
    start, start_tokens = set(owned), set(toks)
    extra = lobby | ({"generals-bossgenerals"} if boss else set())
    todo = {a: [t for t, pos in tokens(buildable(a).get("Prerequisites")) if pos] for a in res
            if buildable(a) is not None and Model._factions_allows(res[a], side)}
    changed = True
    while changed:
        changed = False
        for a, need in todo.items():
            if a not in owned and all(t in toks or t in extra or t.startswith(Model.OPTION_TOKEN_PREFIXES) for t in need):
                own(a)
                changed = True
    return start, start_tokens, owned


factions_of = collections.defaultdict(set)
start_tokens, start_actors = {}, {}

def pack_of(a):
    p = str(rs.actor(a).file).replace("\\", "/")
    if "ContentPacks/" in p:
        bits = p.split("ContentPacks/")[1].split("/")
        return bits[0] + ("/" + bits[1] if bits[1] not in ("yaml", "content.yaml") else "")
    return "rules/" + p.rsplit("/", 1)[-1]


def field(a, trait, key):
    for c in res[a].children:
        if base(c.key) == trait and c.get(key) is not None:
            return c.get(key)
    return None


def display(a):
    n = field(a, "Tooltip", "Name") or a
    return fluent.get(n, n)


def hp_of(a):
    for t in ("GeneralsHealth", "Health"):
        c = res[a].child(t)
        if c is not None and c.get("HP"):
            return fnum(c.get("HP")), t
    return None, None


def buildable(a):
    b = res[a].child("Buildable")
    return b if b is not None and b.get("Queue") else None


def cost_of(a):
    return fnum(field(a, "Valued", "Cost")) or 0.0


def build_ticks(a):
    b = buildable(a)
    d = fnum(b.get("BuildDuration"))
    if d is None or d < 0:
        d = cost_of(a)
    m = fnum(b.get("BuildDurationModifier"))
    return d * (DEFAULT_DURATION_MODIFIER if m is None else m) / 100


def is_upgrade(a):
    r = res[a]
    return (buildable(a) is not None and hp_of(a)[0] is None and r.child("Building") is None
            and r.child("Mobile") is None and r.child("Aircraft") is None and r.child("Plug") is None)


def kind_of(a):
    r = res[a]
    q = (buildable(a).get("Queue") or "").lower()
    if r.child("Plug") is not None:
        return "addon"
    if is_upgrade(a):
        return "promotion" if "promotion" in q else "upgrade"
    if r.child("Building") is not None:
        return "defense" if any(base(c.key) == "Armament" for c in r.children) else "building"
    return "unit"


def placeable(a):
    """False for things that only exist at the start or by deploying (prerequisite 'disabled')."""
    return not any(t == "disabled" and pos for t, pos in tokens(buildable(a).get("Prerequisites")))


for side in sides:
    start_actors[side], start_tokens[side], owned = closure(side)
    for a in owned:
        if buildable(a) is not None and placeable(a):
            factions_of[a].add(side)
boss_only = set()
for a in closure("china", boss=True)[2]:
    if buildable(a) is not None and placeable(a) and "china" not in factions_of[a]:
        boss_only.add(a)
print(len(sides), "selectable sides;", sum(1 for v in factions_of.values() if v), "actors buildable by at least one;",
      len(boss_only), "more for China with the boss option")
side_pack = {}
for f in model.real_factions():
    p = str(f.file).replace("\\", "/").split("ContentPacks/")
    side_pack[f.internal] = "/".join(p[1].split("/")[:2]) if len(p) > 1 else ""


def home(a):
    """The side an item is costed for: the one its pack belongs to, else the first that can build it."""
    ss = sorted(factions_of[a])
    return next((x for x in ss if side_pack.get(x) == pack_of(a)), ss[0])


# ---- what each thing needs first ------------------------------------------
providers = collections.defaultdict(list)
for a in res:
    if buildable(a) is None:
        continue
    toks = set()
    if res[a].child("Plug") is None:
        toks.add(a.lower())
    for c in res[a].children:
        if base(c.key) == "ProvidesPrerequisite":
            toks.add((c.get("Prerequisite") or a).strip().lower())
    for t in toks:
        providers[t].append(a)


def provider(tok, a, side):
    """Cheapest provider this side can build; None when nothing buildable provides it."""
    pool = [p for p in providers.get(tok, []) if p != a and side in factions_of[p]]
    return min(pool, key=lambda p: (pack_of(p) != side_pack.get(side), cost_of(p), p)) if pool else None


def path(a):
    """(ordered list of actors needed first, tokens nothing buildable provides)"""
    side = home(a)
    seen, open_tokens, stack = [], set(), [a]
    while stack:
        cur = stack.pop()
        for t, positive in tokens(buildable(cur).get("Prerequisites")):
            if not positive or t == cur.lower():
                continue
            if t in start_tokens[side] and not re.fullmatch(r"rank\w*", t):
                continue  # held from the first second: starting base, chosen side
            p = provider(t, cur, side)
            if p is None:
                open_tokens.add(t)
            elif p != a and p not in seen:
                seen.append(p)
                stack.append(p)
    return seen, open_tokens


chain = tier_chain.TierChain(model)
anchors = {k: v for k, v in json.loads((ROOT / "docs/balance/class_anchors.json").read_text(encoding="utf-8")).items()
           if isinstance(v, dict)}
anchor_tier = {}
for c, v in anchors.items():
    act = v.get("anchor_actor")
    anchor_tier[c] = (derived.get(act) or {}).get("tier_multiplier") or fnum(v.get("tech_tier")) or 1.0


def common(a):
    b = buildable(a)
    need, open_t = path(a)
    kinds = {p: kind_of(p) for p in need}
    bl = [p for p in need if kinds[p] in ("building", "defense", "addon")]
    rl = [p for p in need if kinds[p] == "upgrade"]
    pl = [p for p in need if kinds[p] == "promotion"]
    own, first = cost_of(a), sum(cost_of(p) for p in bl)
    research = sum(cost_of(p) for p in rl)
    return {
        "id": a, "name": display(a), "pack": pack_of(a), "sides": "all" if len(factions_of[a]) == len(sides) else ", ".join(sorted(factions_of[a])), "costed for": home(a),
        "queue": b.get("Queue"), "cost": tidy(own), "build ticks": tidy(build_ticks(a)),
        "build seconds": round(build_ticks(a) / TICKS_PER_SECOND, 1), "build limit": tidy(b.get("BuildLimit")),
        "prerequisites": b.get("Prerequisites"), "buildings needed first": ", ".join(bl),
        "cost of those buildings": tidy(first), "research needed first": ", ".join(rl),
        "cost of that research": tidy(research), "promotions needed first": ", ".join(pl),
        "cost to field the first one": tidy(own + first + research),
        "other gates": ", ".join(sorted(open_t)),
    }


units, buildings, upgrades, promotions, addons = [], [], [], [], []
no_ledger = []
scope = sorted(a for a in res if buildable(a) is not None and factions_of.get(a))
for a in scope:
    k, row = kind_of(a), common(a)
    led = ledger.get(a)
    row["in upstream ledger"] = "yes" if led else "no"
    if not led:
        no_ledger.append(a)
    if k in ("unit", "building", "defense"):
        hp, src = hp_of(a)
        row["hp"], row["health trait"] = tidy(hp), src
        row["armor"] = ", ".join(dict.fromkeys(
            c.get("Type") for c in res[a].children
            if base(c.key) == "Armor" and c.get("Type") and "shielded" not in c.key))
        row["hp per credit"] = round(hp / cost_of(a), 1) if hp and cost_of(a) else None
        u, du = (dict(led[2]), derived.get(a, {})) if led else ({}, {})
        if hp:
            u["hp"] = {"v": str(hp)}
        arms = u.get("armaments") or []
        row["weapons"] = ", ".join(dict.fromkeys(x["weapon"] for x in arms if x.get("weapon")))
        design = u.get("design") or {}
        cls, why = class_membership.classify(design)
        row["upstream class"], row["class status"] = cls, why
        speed = fnum(field(a, "Mobile", "Speed") or field(a, "Aircraft", "Speed"))
        row["speed"] = tidy(speed)
        probe = dict(u)
        if speed is None:
            probe["speed"] = {"v": "100"}  # upstream's own stand-in for a defense; only used to read DPS and range
        elif not (probe.get("speed") or probe.get("speed_air")):
            probe["speed"] = {"v": str(speed)}
        inp = None
        if led and hp:
            try:
                inp = check_band.unit_inputs(probe, du)
            except Exception as e:
                row["pricing note"] = f"{type(e).__name__}: {e}"[:120]
        if inp:
            row["range"], row["effective dps"] = tidy(inp[2]), round(inp[3], 1)
            row["dps per credit"] = round(inp[3] / cost_of(a), 3) if cost_of(a) else None
            if cls in anchors and speed is not None:
                p = check_band.price_for(cls, anchors[cls], inp, anchor_tier.get(cls, 1.0))
                if p:
                    row["class formula price"] = round(p)
                    row["price / cost"] = round(p / cost_of(a), 2) if cost_of(a) else None
        cc = chain.chain_cost(a)
        row["upstream tier chain cost"] = tidy(cc) if cc is not None else None
        row["upstream tier multiplier"] = round(tier_chain.tier_multiplier(cc), 3) if cc is not None else None
        if k != "unit":
            row["kind"] = k
            pw = [fnum(c.get("Amount")) for c in res[a].children
                  if base(c.key) == "Power" and c.get("Amount") and not c.get("RequiresCondition")]
            row["power"] = tidy(sum(pw)) if pw else None
            row["provides"] = ", ".join(dict.fromkeys(
                (c.get("Prerequisite") or a) for c in res[a].children if base(c.key) == "ProvidesPrerequisite"))
            row["produces queues"] = ", ".join(dict.fromkeys(
                c.get("Produces") for c in res[a].children if base(c.key) == "Production" and c.get("Produces")))
            buildings.append(row)
        else:
            units.append(row)
    elif k == "addon":
        addons.append(row)
    else:
        (upgrades if k == "upgrade" else promotions).append(row)

# ---- what each upgrade and promotion changes -------------------------------
grants = collections.defaultdict(set)  # token -> upgrade or promotion actors
for r in upgrades + promotions + addons:
    a = r["id"]
    grants[a.lower()].add(a)
    for c in res[a].children:
        if base(c.key) == "ProvidesPrerequisite":
            grants[(c.get("Prerequisite") or a).strip().lower()].add(a)
VALUE_KEYS = ("Modifier", "Multiplier", "Weapon", "Step", "PercentageStep", "Amount", "MaxStrength", "MaxPercentageStrength",
              "Type", "Ammo", "Range", "Actor", "Actors", "ChargeInterval", "Interval", "Capacity")
COSMETIC = re.compile(r"^(With|Render|ActorStat|Tooltip|Voice|Announce|IssueOrder|Selection|Ambient|Leaves|Contrail|Play)")
effects = []
for a in res:
    if a not in ("Player", "player") and not factions_of.get(a):
        continue
    kids = res[a].children
    cond = collections.defaultdict(set)  # condition -> {(upgrade, positive)}
    for c in kids:
        b = base(c.key)
        if b == "GrantConditionOnPrerequisite" and c.get("Condition"):
            for t, pos in tokens(c.get("Prerequisites")):
                for up in grants.get(t, ()):
                    cond[c.get("Condition").lower()].add((up, pos))
        if b == "GrantConditionOnProduction" and c.get("Condition"):
            for t, _ in tokens(c.get("Actors")):
                for up in grants.get(t, ()):
                    cond[c.get("Condition").lower()].add((up, True))
    for _ in range(3):
        for c in kids:
            if base(c.key) == "GrantCondition" and c.get("Condition"):
                for t, pos in tokens(c.get("RequiresCondition")):
                    for up, p in list(cond.get(t, ())):
                        cond[c.get("Condition").lower()].add((up, p == pos))
    for c in kids:
        b = base(c.key)
        if b.startswith("GrantCondition") or COSMETIC.match(b):
            continue
        hits = set()
        for t, pos in tokens(c.get("RequiresCondition")):
            hits |= {(up, p == pos) for up, p in cond.get(t, ())}
        if b not in ("Buildable", "ProvidesPrerequisite"):
            for t, pos in tokens(c.get("Prerequisites")):
                hits |= {(up, pos) for up in grants.get(t, ())}
        if b == "Buildable":
            hits = {(up, True) for t, pos in tokens(c.get("Prerequisites")) if pos for up in grants.get(t, ())}
        val = "; ".join(f"{k}={c.get(k)}" for k in VALUE_KEYS if c.get(k) is not None)
        for up, on in hits:
            if up == a or (a.lower() != "player" and not (factions_of[up] & factions_of[a])):
                continue
            effects.append({
                "upgrade": up, "upgrade name": display(up), "affects": a, "affects name": display(a),
                "trait": "unlocks" if b == "Buildable" else c.key, "effect": "" if b == "Buildable" else val,
                "alone": len(tokens(c.get("RequiresCondition"))) == 1 or bool(c.get("Prerequisites")),
                "when": "on once bought" if on else "off once bought"})
seen, uniq = set(), []
for e in effects:
    k = tuple(e.values())
    if k not in seen:
        seen.add(k)
        uniq.append(e)
effects = sorted(uniq, key=lambda e: (e["upgrade"], e["trait"], e["affects"]))
by_up = collections.defaultdict(list)
for e in effects:
    by_up[e["upgrade"]].append(e)
for r in upgrades + promotions + addons:
    es = by_up.get(r["id"], [])
    r["things changed"] = len({e["affects"] for e in es if e["trait"] != "unlocks"})
    r["things unlocked"] = len({e["affects"] for e in es if e["trait"] == "unlocks"})
    tally = collections.defaultdict(set)
    for e in es:
        if e["trait"] != "unlocks":
            tally[(base(e["trait"]), e["effect"], e["when"])].add(e["affects"])
    r["what it changes"] = " | ".join(
        f"{t} {v} ({len(s)}{', off' if w.startswith('off') else ''})"
        for (t, v, w), s in sorted(tally.items(), key=lambda x: -len(x[1]))[:12])
    r["effect found"] = "yes" if es else "no"

# ---- economy and support powers --------------------------------------------
economy, powers = [], []
ECON = {"Harvester", "CashTrickler", "ResourceValueMultiplier", "ResourcePurifier", "Refinery", "GeneralsRefinery"}
for a in scope:
    for c in res[a].children:
        b = base(c.key)
        flat = "; ".join(f"{g.key}={g.value}" for g in c.children if g.value and g.key not in ("Resources",))[:300]
        if b in ECON:
            economy.append({"id": a, "name": display(a), "pack": pack_of(a), "kind": kind_of(a), "cost": tidy(cost_of(a)),
                            "trait": c.key, "settings": flat})
        if b.endswith("Power") and b != "Power" and c.get("ChargeInterval") is not None:
            ci = fnum(c.get("ChargeInterval"))
            powers.append({"host": a, "host name": display(a), "pack": pack_of(a), "trait": c.key,
                           "power": fluent.get(c.get("Name") or "", c.get("Name")), "charge ticks": tidy(ci),
                           "charge seconds": round(ci / TICKS_PER_SECOND) if ci else None,
                           "prerequisites": c.get("Prerequisites"), "cost": tidy(c.get("Cost"))})

# ---- groups and per-side counts (strength is measured by side_strength.py) ---
GROUPS = (("infantry", "infantry"), ("aircraft", "aircraft"), ("naval", "naval"), ("vehicle", "vehicles"))
healers = []
for r in units + buildings:
    q = r["queue"].lower()
    r["group"] = "defenses" if r.get("kind") == "defense" else next((g for k, g in GROUPS if k in q), "other")
    if (r.get("effective dps") or 0) < 0:
        healers.append(r["id"])  # negative damage = repairs or heals; no combat value


def med(v):
    v = sorted(v)
    return None if not v else round((v[len(v) // 2] + v[(len(v) - 1) // 2]) / 2, 2)


side_rows = []
for side in sides:
    mine = lambda t: [r for r in t if side in factions_of[r["id"]] and home(r["id"]) == side]
    row = {"side": side, "name": fluent.get(model.factions[side].name, model.factions[side].name),
           "units": len(mine(units)), "buildings and defenses": len(mine(buildings)), "upgrades": len(mine(upgrades)),
           "promotions": len(mine(promotions)), "cost of every upgrade": tidy(float(sum(r["cost"] or 0 for r in mine(upgrades))))}
    row["median cost to field the first of a unit"] = med([r["cost to field the first one"] for r in mine(units)])
    side_rows.append(row)
# ---- output -----------------------------------------------------------------
args.out.mkdir(parents=True, exist_ok=True)
tables = {"sides": side_rows, "units": units, "buildings": buildings, "upgrades": upgrades, "promotions": promotions, "addons": addons,
          "upgrade_effects": effects, "economy": economy, "support_powers": powers}
for n, rows in tables.items():
    cols = list(dict.fromkeys(k for r in rows for k in r))
    with open(args.out / f"{n}.csv", "w", newline="", encoding="utf-8-sig") as fh:
        w = csv.DictWriter(fh, cols)
        w.writeheader()
        w.writerows(rows)
    print(f"{n}: {len(rows)} rows")
summary = {"sides": sides, "buildable": len(scope), "not in ledger": sorted(no_ledger),
           "healers and repairers, no combat value": sorted(healers),
           "only with the boss option": sorted(boss_only),
           "starting base": {k: sorted(v) for k, v in start_actors.items()},
           "buildable by no selectable side": sorted(a for a in res if buildable(a) is not None and not factions_of.get(a)
                                                     and a not in boss_only)}
(args.out / "summary.json").write_text(json.dumps(summary, indent=1), encoding="utf-8")
print("in scope", len(scope), "| not in a ledger", len(no_ledger), "| queue but no side reaches it",
      len(summary["buildable by no selectable side"]))
