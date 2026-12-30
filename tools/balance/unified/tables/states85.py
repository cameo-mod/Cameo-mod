"""Step 8, the fit's tools: the reference targets and today's damage, as the fit of the table uses them."""
import collections, csv, json, math, pathlib, re, runpy, shutil, sys

from where import HERE, IN
exec((HERE / "check85.py").read_text(encoding="utf-8").split('what = sys.argv[1]')[0])
# ---- the fit's tools: the reference targets and today's damage
MINI = H / "inv"; MINI.mkdir(exist_ok=True)
for name in ("units", "buildings", "upgrades", "strength", "sides", "three_words", "doubled_damage"):
    rows = rd(IN / "inventory" / f"{name}.csv")
    if "id" in rows[0]:
        rows = [r for r in rows if r["id"].lower() in LN]
    with open(MINI / f"{name}.csv", "w", newline="", encoding="utf-8-sig") as h:
        w = csv.DictWriter(h, list(rows[0])); w.writeheader(); w.writerows(rows)
miniyaml.Ruleset._merge_files = staticmethod(lambda paths: FULL([p for p in paths if p.name != "unified_balance.yaml"]))
argv = sys.argv; sys.argv = ["side_strength.py", "--root", str(TREE), "--inventory", str(MINI)]
S = runpy.run_path(str(T / "side_strength.py"), run_name="side_strength"); sys.argv = argv
miniyaml.Ruleset._merge_files = staticmethod(FULL)
rsb = S["rs"]; lower = S["lower"]
U, W, TT = TAB_NEW
tg = collections.Counter()
for x in rd(MINI / "three_words.csv"):
    if x["complete"]:
        s = S["state"](rsb.resolve(lower[x["id"].lower()]), frozenset(), x["group today"] == "aircraft")
        if s:
            tg[(x["weight"], x["unit type"], x["class group"], tuple(s["armor"]), s["targets"], s["maxhp"])] += 1.0
TG = list(tg.items())
LW = {n.lower(): n for n in rsb.weapons if not n.startswith("^")}
HURT = {}


def weapon(n):
    return S["weapon"](LW.get(n, n))


def hurts(n):
    if n not in HURT:
        w = weapon(n); major, old = [], []
        if w:
            top = max((h[0] for h in w["heads"]), default=0)
            hh = [h for h in w["heads"] if (h[0] >= .5 * top if top else h[2])]
            for i, ((we, ty, g, ar, tt, mh), k) in enumerate(TG):
                if not (w["valid"] & tt) or w["invalid"] & tt or not (S["hit"](w, (), tt, mh) > 0 and S["hit"](w, ar, tt, mh) > 0):
                    continue
                old.append(i)
                if any(h[6] & tt and not h[7] & tt for h in hh):
                    major.append(i)
        HURT[n] = (major, old)
    return HURT[n]


def layer_(d, v, row, i):
    we, ty, g = TG[i][0][:3]
    tys = ty.split(" + ")
    return (TT["0", d, we] * math.exp(sum(math.log(TT["1", v, t]) for t in tys) / len(tys)) * TT["2", row, g]) ** (1 / 3) / 100


def common(a, b):
    return sorted(set(hurts(a)[0]) & set(hurts(b)[0])) or sorted(set(hurts(a)[1]) & set(hurts(b)[1]))


def mean(idx, f):
    total = sum(TG[i][1] for i in idx)
    return sum(TG[i][1] * f(i) for i in idx) / total


def advantage(atk, start, st_):
    """(today, new) damage a volley of the state weapon over the starting one, geometric mean over the targets both hurt"""
    idx = common(start, st_)
    a, b = W.get((start, atk)), W.get((st_, atk))
    if not idx or not a or not b:
        return None
    wa, wb = weapon(start), weapon(st_)
    today = math.exp(mean(idx, lambda i: math.log(S["hit"](wb, TG[i][0][3], TG[i][0][4], TG[i][0][5]) * wb["burst"] / (S["hit"](wa, TG[i][0][3], TG[i][0][4], TG[i][0][5]) * wa["burst"]))))
    new = math.exp(mean(idx, lambda i: math.log(S["hit"](wb, (), TG[i][0][4], TG[i][0][5]) * wb["burst"] / (S["hit"](wa, (), TG[i][0][4], TG[i][0][5]) * wa["burst"]))
                                   + math.log(layer_(b["type"], b["delivery"], b["row"], i) / layer_(a["type"], a["delivery"], a["row"], i)))) * b["factor"] / a["factor"]
    return today, new


def holds(cond):
    e = re.sub(r"[A-Za-z_][A-Za-z0-9_.\-@]*", "0", cond or "1").replace("&&", " and ").replace("||", " or ")
    return bool(eval(re.sub(r"!(?!=)", " not ", e), {}, {}))
