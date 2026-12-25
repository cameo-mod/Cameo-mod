#!/usr/bin/env python3
"""Every upgraded, ranked, deployed or garrisoned weapon of a unit against its starting weapon, in a unified balance table.

    py check_states.py --root TREE [--table TSV] [--weak 0.97] [--out states_check.csv]

A state is what the unit fires with a condition granted: all its weapons together, so a gun that is added counts as added.
Damage a second is worked out as the game does it (the fixed part off every shot), per kind of target. Finds: a damaging weapon
without a W row for its unit's attacker class; a state that is not weaker than the start without the balance and is with it
(by more than the margin, --weak 0.97). Lists, without failing on them, a state that loses over a tenth of its advantage, a
passenger's weapon that loses more, a weapon with the same warheads and projectile as the one it replaces but another kind of row, and missile, laser and
instant-hit rows filed as cannon. "Without the balance" is the same tree minus every unified_balance.yaml.
Reads only. Exit code 1 when a row is missing or a state is weaker."""
import argparse, collections, csv, itertools, math, pathlib, re, sys

WEIGHTS = ["Scout", "Light", "Medium", "Heavy", "Superheavy"]
KINDS = ["Infantry", "Vehicle", "Aircraft", "Building"]
DAMAGE = {"AreaDamage", "AreaDamagePercentage", "SpreadDamage", "TargetDamage", "HealthPercentageDamage", "GeneralsAreaDamage", "GeneralsAreaDamagePercentage", "WarpDamage"}
PLATING = {"HAZMAT", "COMPOSITE", "BLAST", "REFLECTOR", "ARMOR"}
base = lambda k: k.split("@")[0]


def num(s, d=0.0):
    try:
        return float(str(s).strip())
    except (TypeError, ValueError):
        return d


def value(expr, tokens):
    e = re.sub(r"[A-Za-z_][\w.\-@]*", lambda m: str(int(tokens.get(m[0], 1 if m[0] == "true" else 0))), expr)
    e = re.sub(r"!(?!=)", " not ", e.replace("&&", " and ").replace("||", " or "))
    try:
        return bool(eval(e, {"__builtins__": {}}))
    except Exception:                                      # noqa: BLE001
        return False


def names(s):
    return {t.strip() for t in str(s or "").split(",") if t.strip()}


class Balance:
    """the rules of one tree, with and without the balance, and one table"""

    def __init__(self, root, table=None):
        root = pathlib.Path(root).resolve()
        sys.dont_write_bytecode = True
        sys.path[:0] = [str(pathlib.Path(__file__).resolve().parent), str(root / "tools" / "audit"), str(root / "tools" / "balance")]
        for p in pathlib.Path(__file__).resolve().parents:
            if (p / "formula" / "tools" / "engine_rules.py").exists():
                sys.path.append(str(p / "formula" / "tools"))
        import engine_rules
        miniyaml = engine_rules.patch()
        full = miniyaml.Ruleset.__dict__["_merge_files"].__func__
        from cameo_model import Model
        import effective_heaviness, percentage_damage
        self.eh, self.pd = effective_heaviness, percentage_damage
        self.rs = Model(root).rs
        _ = self.rs.actors, self.rs.weapons
        miniyaml.Ruleset._merge_files = staticmethod(lambda paths: full([p for p in paths if p.name != "unified_balance.yaml"]))
        self.rs0 = Model(root).rs
        _ = self.rs0.actors, self.rs0.weapons
        miniyaml.Ruleset._merge_files = staticmethod(full)
        self.low = {n.lower(): n for n in self.rs.actors if not n.startswith("^")}
        self.U, self.W, self.TT = {}, {}, {}
        for p in (l.split("\t") for l in pathlib.Path(table or root / "mods/cameo/rules/unified_balance.tsv").read_text(encoding="utf-8").split("\n") if l):
            if p[0] == "U":
                self.U[p[1].lower()] = dict(weight=p[2], types=p[3].split("+"), group=p[4], armor=int(p[5]), attacker=p[6], factor=int(p[7]) / 1e6)
            elif p[0] == "W":
                self.W[p[1].lower(), p[2]] = dict(factor=int(p[3]) / 1e6, type=p[4], delivery=p[5], row=p[6].strip())
            elif p[0] == "T":
                self.TT[p[1], p[2], p[3]] = int(p[4].strip())
        self._heads, self._armor, self._hp, self._today, self._types = {}, {}, {}, {}, {}
        self.riders = {str(c.get("Condition")) for n in self.rs.actors.values() for c in n.children if base(c.key) == "GrantExternalConditionToTransport" and c.get("Condition")}

    # ---- actors
    def actor(self, a):
        return self.rs.resolve(self.low[a])

    def hp(self, a):
        if a not in self._hp:
            r = self.actor(a)
            self._hp[a] = next((num(r.child(k).get("HP")) for k in ("GeneralsHealth", "Health") if r.child(k) is not None and r.child(k).get("HP")), 0.0)
        return self._hp[a]

    def armor_types(self, a):
        if a not in self._armor:
            self._armor[a] = tuple(sorted(str(c.get("Type")) for c in self.actor(a).children if base(c.key) == "Armor" and c.get("Type") and self.holds(str(c.get("RequiresCondition") or ""), set())))
        return self._armor[a]

    def start_conditions(self, a):
        r = self.actor(a)
        return {str(c.get("UndeployedCondition")) for c in r.children if c.get("UndeployedCondition")} | {str(c.get("Condition")) for c in r.children if base(c.key) == "GrantCondition" and not c.get("RequiresCondition")}

    @staticmethod
    def holds(cond, on):
        e = re.sub(r"[A-Za-z_][A-Za-z0-9_.\-@]*", lambda m: "1" if m[0] in on else "0", cond or "1").replace("&&", " and ").replace("||", " or ")
        try:
            return bool(eval(re.sub(r"!(?!=)", " not ", e), {"__builtins__": {}}))
        except Exception:                                  # noqa: BLE001
            return False

    def arm_traits(self, a):
        """(name, weapon, needs, paused by) of every armament an attack trait or a garrison can use"""
        r = self.actor(a)
        fire = [c for c in r.children if base(c.key).startswith("Attack")]
        allowed = set().union(*(names(c.get("Armaments") or "primary, secondary") for c in fire)) if fire else set()
        out = []
        for c in r.children:
            if base(c.key) == "Armament" and c.get("Weapon"):
                name = str(c.get("Name") or "primary")
                wn = str(c.get("Weapon")).strip().lower()
                if (name in allowed or name == "garrisoned") and self.heads(wn):
                    out.append((name, wn, str(c.get("RequiresCondition") or ""), str(c.get("PauseOnCondition") or "")))
        return out

    def start_tokens(self, a):
        r = self.actor(a)
        on = {str(c.get("UndeployedCondition")): 1 for c in r.children if c.get("UndeployedCondition")}
        on |= {str(c.get("Condition")): 1 for c in r.children if base(c.key) == "GrantCondition" and not c.get("RequiresCondition")}
        on |= {str(c.get("AmmoCondition")): int(num(c.get("Ammo"), 1)) for c in r.children if base(c.key) == "AmmoPool" and c.get("AmmoCondition")}
        return on

    def active(self, a, tokens, garrison=False):
        """the weapons that fire with these conditions granted, one entry per armament (garrison: from inside a building)"""
        return tuple(sorted(w for n, w, need, stop in self.arm_traits(a) if (n == "garrisoned") == garrison and value(need or "1", tokens) and not (stop and value(stop, tokens))))

    @staticmethod
    def grants(need, start):
        """the smallest changes to the start's conditions that make this armament fire (each branch of an ||, counts and all)"""
        choices = {}
        for m in re.finditer(r"([A-Za-z_][\w.\-@]*)\s*(>=|<=|==|!=|>|<)?\s*(\d+)?", need):
            token, _op, k = m.groups()
            if token in ("true", "false"):
                continue
            vals = choices.setdefault(token, {start.get(token, 0), 0, 1})
            if k is not None:
                vals |= {int(k), int(k) + 1}
        tokens = sorted(choices)
        if math.prod(len(choices[t]) for t in tokens) > 20000:
            return []
        out = []
        for combo in itertools.product(*(sorted(choices[t]) for t in tokens)):
            g = {**start, **dict(zip(tokens, combo))}
            if value(need, g):
                changed = frozenset(t for t in tokens if g.get(t, 0) != start.get(t, 0))
                out.append((len(changed), sum(g[t] for t in changed), sorted(changed), g))
        out.sort(key=lambda x: x[:3])
        least = out[0][0] if out else 0
        seen, best = set(), []
        for n, _total, changed, g in out:
            if n == least and tuple(changed) not in seen:
                seen.add(tuple(changed)); best.append((changed, g))
        return best

    def states(self, a):
        """(label, weapons at the start, weapons firing, conditions granted) for every way conditions change what the unit fires"""
        start = self.start_tokens(a)
        for garrison in (False, True):
            first = self.active(a, start, garrison); seen = {first}
            for name, _w, need, stop in self.arm_traits(a):
                if (name == "garrisoned") != garrison or not need or (value(need, start) and not (stop and value(stop, start))):
                    continue
                for changed, g in self.grants(need, start):
                    now = self.active(a, g, garrison)
                    if first and now and now not in seen:
                        seen.add(now)
                        yield ("garrisoned: " if garrison else "") + need + " [" + ", ".join(f"{t}={g[t]}" for t in changed) + "]", first, now, changed

    def armaments(self, a):
        return self.arm_traits(a)

    def passenger_tokens(self, a):
        """conditions a passenger grants: a weapon swapped by them is another role, not an upgrade"""
        out = set(self.riders)
        for c in self.actor(a).children:
            for x in c.children:
                if x.key == "PassengerConditions":
                    out |= {str(y.value) for y in x.children}
        return out

    def death_weapons(self, a):
        out = set()
        for c in self.actor(a).children:
            if base(c.key) in ("Explodes", "FireWarheadsOnDeath", "FireProjectilesOnDeath"):
                for key in ("Weapon", "EmptyWeapon", "Weapons"):
                    out |= {x.strip().lower() for x in str(c.get(key) or "").split(",") if x.strip() and self.heads(x.strip().lower())}
        return out

    def firepower(self, a):
        m = 1.0
        for c in self.actor(a).children:
            if base(c.key) == "FirepowerMultiplier" and not c.get("RequiresCondition"):
                m *= num(c.get("Modifier"), 100) / 100
        return m

    # ---- weapons
    def heads(self, wn):
        """each damage warhead as the engine reads it today: flat, armor table, health share, its table, area, generals table, targets"""
        if wn not in self._heads:
            w = self.rs.resolve_weapon(wn); out = []
            for x in (w.children if w is not None else ()):
                ty, d = str(x.value), num(x.get("Damage"))
                if base(x.key) != "Warhead" or not d or d <= 0 or ty not in DAMAGE:
                    continue
                area = "AreaDamage" in ty; vs = self.pd.versus_table(x); flat, pct, pvs = d, 0.0, vs
                if area:
                    h, shared = self.eh.heaviness_of(x), self.eh.heaviness_mode_of(x) == self.eh.MODE_SHARED
                    eff = self.eh.shared_versus_profile(vs, h) if shared else self.eh.versus_profile(vs, h)
                    scale = int(num(x.get("PercentageScale")))
                    if ty.endswith("Percentage"):
                        flat, pct, pvs = 0.0, d / num(x.get("PercentageDenominator"), 100), eff
                    elif scale > 0:
                        u = self.pd.shared_folded_units(int(d), scale, h)[1] if shared else self.pd.folded_units(int(d), scale)[1]
                        pct = u / num(x.get("PercentageDenominator"), 10000)
                        pvs = eff if shared else self.eh.percentage_profile(vs, self.pd.versus_table(x, "PercentageVersus"), self.pd.versus_table(x, "PercentageVersusLight"), self.pd.versus_table(x, "PercentageVersusHeavy"), h)
                    vs = eff
                elif ty == "HealthPercentageDamage":
                    flat, pct = 0.0, d / 100
                out.append((flat, vs, pct, pvs, area, self.pd.versus_table(x, "GenVersus"), names(x.get("ValidTargets") or "Ground, Water"), names(x.get("InvalidTargets"))))
            self._heads[wn] = out
        return self._heads[wn]

    def cycle(self, wn):
        w = self.rs.resolve_weapon(wn); burst = int(num(w.get("Burst"), 1))
        gaps = [num(t) for t in str(w.get("BurstDelays") or w.get("BurstDelay") or "5").split(",") if t.strip()] or [5]
        return max(num(w.get("ReloadDelay"), 1) + sum(gaps[i % len(gaps)] for i in range(burst - 1)), 1), burst

    def projectile(self, wn):
        p = self.rs.resolve_weapon(wn).child("Projectile")
        return str(p.value) if p is not None else "-"

    def tags(self, wn):
        return tuple(x.key.split("@")[-1] for x in self.rs.resolve_weapon(wn).children if base(x.key) == "Warhead" and str(x.value) in DAMAGE)

    def today(self, wn, target, types):
        """one shot without the balance"""
        key = (wn, target, types)
        if key not in self._today:
            self._today[key] = self._today_(wn, target, types)
        return self._today[key]

    def _today_(self, wn, target, types):
        armor, hp, total = self.armor_types(target), self.hp(target), 0.0

        def percent(table, area, gen):
            rows = [(x, table[x]) for x in armor if x in table]
            if area:
                body = [v for x, v in rows if x not in PLATING]; plate = [v for x, v in rows if x in PLATING]
                p = 100.0 if not body else 0.0 if min(body) <= 0 else math.exp(sum(map(math.log, body)) / len(body))
                p = p * min(plate) / 100 if plate else p
            else:
                p = 100.0
                for _x, v in rows:
                    p *= v / 100
            for x in armor:
                if x in gen:
                    p *= gen[x] / 100
            return p / 100
        for flat, vs, pct, pvs, area, gen, ok, no in self.heads(wn):
            if ok & types and not no & types:
                total += flat * percent(vs, area, gen) + (pct * hp * percent(pvs, area, gen) if pct else 0.0)
        return total

    def layer(self, row, target):
        t = self.U[target]
        a = self.TT["0", row["type"], t["weight"]]
        b = math.exp(sum(math.log(self.TT["1", row["delivery"], x]) for x in t["types"]) / len(t["types"]))
        return round((a * b * self.TT["2", row["row"], t["group"]]) ** (1 / 3))

    def new(self, unit, wn, target, types, shots, fp, row=None):
        """`shots` shots with the balance (UnifiedBalance.Final: every shot loses the fixed part once)"""
        row = row or self.W.get((wn, self.U[unit]["attacker"]))
        if not row:
            return None
        t = self.U[target]; lay = self.layer(row, target); hp = self.hp(target); calls = []
        for flat, _vs, pct, _pvs, _area, _gen, ok, no in self.heads(wn):
            if ok & types and not no & types:
                for raw in (flat, pct * hp):
                    d1 = raw * fp * row["factor"] * self.U[unit]["factor"] * lay / 100
                    if d1 >= 1:
                        calls.append((d1, d1 * 100 / (100 + t["armor"])))
        total = 0.0
        for _ in range(shots):
            left = 0.0 if row["type"] in ("Fire", "Chemical") else 10 * t["armor"]
            for d1, d2 in calls:
                r = max(max(1.0, d1 / 10), d2 - left); left = max(0.0, left - (d2 - r)); total += r
        return total

    # ---- the check
    def target_types(self, a, air):
        if (a, air) not in self._types:
            on = self.start_conditions(a) | ({"airborne"} if air else set())
            self._types[a, air] = frozenset().union(*(names(c.get("TargetTypes")) for c in self.actor(a).children if base(c.key).endswith("Targetable") and self.holds(str(c.get("RequiresCondition") or ""), on)))
        return self._types[a, air]

    def targets(self):
        """per kind: every buildable unit of the table with that one type, with its own armor, health and target types"""
        out = {}
        for kind in KINDS:
            out[kind] = [(a, t) for a, t in ((a, self.target_types(a, kind == "Aircraft")) for a, x in sorted(self.U.items())
                         if a in self.low and x["types"] == [kind] and self.hp(a) and self.actor(a).child("Buildable") is not None) if t]
        return out

    def ratios(self, unit, start, state, targets, override=None):
        """per kind of target: (the state's weapons together over the start's, without the balance, with it), both a second.
        A kind counts when both sides reach a quarter of its units."""
        fp = self.firepower(unit); override = override or {}; out = {}
        for kind, picks in targets.items():
            a, b = [], []
            for t, types in picks:
                got = []
                for side in (start, state):
                    today = new = 0.0
                    for wn in side:
                        cyc, shots = self.cycle(wn)
                        d = self.today(wn, t, types) * shots * fp
                        row = override.get(wn) or self.W.get((wn, self.U[unit]["attacker"]))
                        today += d / cyc
                        new += (self.new(unit, wn, t, types, shots, fp, row) if row else d) / cyc
                    got.append((today, new))
                (t0, n0), (t1, n1) = got
                if t0 > 0 and t1 > 0 and n0 > 0 and n1 > 0:
                    a.append(math.log(t1 / t0)); b.append(math.log(n1 / n0))
            if a and len(a) >= len(picks) / 4:       # a weapon that reaches only a few of a kind is not aimed at it
                out[kind] = (math.exp(sum(a) / len(a)), math.exp(sum(b) / len(b)))
        return out

    @staticmethod
    def overall(res, i):
        return math.exp(sum(math.log(v[i]) for v in res.values()) / len(res))


def check(bal, weak=0.97):
    targets, found, compared = bal.targets(), [], 0
    for unit in sorted(set(bal.U) & set(bal.low)):
        atk = bal.U[unit]["attacker"]
        for wn in sorted({w for _n, w, _c, _p in bal.armaments(unit)} | bal.death_weapons(unit)):
            if (wn, atk) not in bal.W:
                found.append(dict(unit=unit, problem="no row", start="", state=wn, today="", new="", kinds="", condition=""))
        for cond, start, now, granted in bal.states(unit):
            compared += 1
            res = bal.ratios(unit, start, now, targets)
            if not res:
                continue
            t, n = bal.overall(res, 0), bal.overall(res, 1)
            kinds = ", ".join(f"{k} {a:.2f}>{b:.2f}" for k, (a, b) in res.items())
            new_w = sorted(set(now) - set(start)); old_w = sorted(set(start) - set(now))
            label = dict(start=" + ".join(old_w or sorted(set(start))), state=" + ".join(new_w or sorted(set(now))), condition=cond)
            rider = bool(bal.passenger_tokens(unit) & set(granted))
            if rider:
                if n < weak * t:
                    found.append(dict(unit=unit, problem="passenger weapon loses more", today=round(t, 2), new=round(n, 2), kinds=kinds, **label))
            elif t >= weak and n < weak and n < weak * t:
                found.append(dict(unit=unit, problem="weaker than the start", today=round(t, 2), new=round(n, 2), kinds=kinds, **label))
            elif n < 0.9 * t:
                found.append(dict(unit=unit, problem="advantage down over a tenth", today=round(t, 2), new=round(n, 2), kinds=kinds, **label))
            for wn in new_w:
                for other in old_w:
                    a, b = bal.W.get((other, atk)), bal.W.get((wn, atk))
                    if a and b and (a["type"], a["delivery"]) != (b["type"], b["delivery"]) and bal.projectile(other) == bal.projectile(wn) and bal.tags(other) == bal.tags(wn):
                        found.append(dict(unit=unit, problem="another row than its twin", start=other, state=wn, today=round(t, 2), new=round(n, 2),
                                          kinds=f"{a['type']}/{a['delivery']} against {b['type']}/{b['delivery']}", condition=cond))
    return targets, compared, found


def cannon_filed(bal):
    return sorted({wn for (wn, _a), r in bal.W.items() if r["delivery"] == "Cannon" and bal.rs.resolve_weapon(wn) is not None and re.match(r"Missile$|LaserZap|InstantHit|LightningZap|TeslaZap", bal.projectile(wn))})


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--root", required=True); ap.add_argument("--table"); ap.add_argument("--weak", type=float, default=0.97); ap.add_argument("--out", default="states_check.csv")
    a = ap.parse_args(); sys.stdout.reconfigure(encoding="utf-8")
    bal = Balance(a.root, a.table)
    targets, compared, found = check(bal, a.weak)
    with open(a.out, "w", newline="", encoding="utf-8-sig") as h:
        w = csv.DictWriter(h, ["unit", "problem", "start", "state", "today", "new", "kinds", "condition"]); w.writeheader(); w.writerows(found)
    print("targets:", {k: len(v) for k, v in targets.items()})
    count = collections.Counter(f["problem"] for f in found)
    print(f"states compared {compared} | " + ", ".join(f"{k}: {v}" for k, v in count.items()) + f" | missile, laser or instant-hit rows filed as cannon: {len(cannon_filed(bal))}")
    for f in found:
        if f["problem"] != "another row than its twin":
            print("  ", f["problem"], "|", f["unit"], "|", f["start"], "->", f["state"], "|", f["today"], f["new"], "|", f["kinds"][:120])
    sys.exit(1 if count["no row"] or count["weaker than the start"] else 0)
