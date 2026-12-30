"""Every gun a passenger or a garrison fires, against the same soldier's gun outside.

    garr_scan.py [TREE]"""
import csv, math, pathlib, sys

H = pathlib.Path(__file__).resolve().parent; B = H.parents[2]
sys.path.insert(0, str(B / "state_checks")); sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding="utf-8")
from check_states import Balance, base, names, num, value  # noqa: E402

TREE = B / "checkouts" / (sys.argv[1] if len(sys.argv) > 1 else "generals_tree")
bal = Balance(TREE)
rs = bal.rs
actors = {n.lower(): n for n in rs.actors if not n.startswith("^")}
res = {}


def actor(a):
    if a not in res:
        res[a] = rs.resolve(actors[a])
    return res[a]


def trait(a, *kinds):
    return [c for c in actor(a).children if base(c.key) in kinds or any(base(c.key).startswith(k) for k in kinds)]


hosts = {}
for a in actors:
    for c in trait(a, "AttackGarrisoned", "AttackOpenTopped"):
        hosts[a] = names(c.get("Armaments") or "primary, secondary")
inside_names = set().union(*hosts.values()) if hosts else set()
print(len(hosts), "carriers let passengers fire; armament names they fire:", sorted(inside_names))


def arms(a):
    return [(str(c.get("Name") or "primary"), str(c.get("Weapon")).strip().lower(), str(c.get("RequiresCondition") or ""), str(c.get("PauseOnCondition") or ""))
            for c in actor(a).children if base(c.key) == "Armament" and c.get("Weapon")]


def own_names(a):
    fire = [c for c in actor(a).children if base(c.key).startswith("Attack") and "Garrison" not in c.key and "OpenTopped" not in c.key]
    return set().union(*(names(c.get("Armaments") or "primary, secondary") for c in fire)) if fire else {"primary", "secondary"}


def start_on(a):
    r = actor(a)
    on = {str(c.get("UndeployedCondition")): 1 for c in r.children if c.get("UndeployedCondition")}
    on |= {str(c.get("Condition")): 1 for c in r.children if base(c.key) == "GrantCondition" and not c.get("RequiresCondition")}
    return on


def hurts(wn):
    return bool(bal.heads(wn))


soldiers = [a for a in actors if trait(a, "Passenger") and any(n in inside_names and hurts(w) for n, w, _c, _p in arms(a))]
print(len(soldiers), "actors can ride and have a gun a carrier fires")
findings = []
for s in soldiers:
    start = start_on(s)
    grants = [dict()]
    for n, w, need, _p in arms(s):
        if need:
            for _changed, g in bal.grants(need, start):
                grants.append({k: v for k, v in g.items() if g[k] != start.get(k, 0)})
    seen = set()
    for extra in grants:
        on = {**start, **extra}
        ins = sorted(w for n, w, need, stop in arms(s) if n in inside_names and hurts(w) and value(need or "1", on) and not (stop and value(stop, on)) and n == "garrisoned")
        out = sorted(w for n, w, need, stop in arms(s) if n in own_names(s) and n != "garrisoned" and hurts(w) and value(need or "1", on) and not (stop and value(stop, on)))
        if not ins or not out or ins == out or (tuple(ins), tuple(out)) in seen:
            continue
        seen.add((tuple(ins), tuple(out)))
        findings.append((s, tuple(sorted(extra)), ins, out))
print(len(findings), "soldier and state pairs where the gun from inside has another name than the gun outside")
for s, extra, ins, out in findings:
    u = bal.U.get(s); atk = u["attacker"] if u else None
    print("  ", s, "|", atk, "|", extra, "| inside", ins, [("row" if (w, atk) in bal.W else "NO ROW") for w in ins], "| outside", out, [("row" if (w, atk) in bal.W else "NO ROW") for w in out])
