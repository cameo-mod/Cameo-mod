"""Step 8: which upgraded or elite weapons sit in another table row than their start although they are the same kind of weapon."""
import collections, csv, math, pathlib, re, shutil, sys

from where import HERE
exec((HERE / "deep85.py").read_text(encoding="utf-8").split("# ---- (a) the translation of every row")[0])
exec(re.search(r"(?ms)^# ---- \(b\) every state.*?^def cycle\(n\):.*?\n    return[^\n]*\n", (HERE / "deep85.py").read_text(encoding="utf-8"))[0])
exec(re.search(r"(?ms)^def fp_of\(u\):.*?^    return res\n", (HERE / "final85.py").read_text(encoding="utf-8"))[0])
exec(re.search(r"(?ms)^# ---- the fit's tools.*?^TG = list\(tg\.items\(\)\)\n", (HERE / "states85.py").read_text(encoding="utf-8"))[0])
exec(re.search(r"(?ms)^LW = .*?^def layer_\(d, v, row, i\):.*?/ 100\n", (HERE / "states85.py").read_text(encoding="utf-8"))[0])


def proj(n):
    p = NOBAL.resolve_weapon(n).child("Projectile")
    return str(p.value) if p is not None else "-"


def tags(n):
    return tuple(x.key.split("@")[-1] for x in NOBAL.resolve_weapon(n).children if x.key.startswith("Warhead") and str(x.value) in DAMAGE)


def fit(n, d, v, row):
    w = weapon(n); idx = hurts(n)[0] or hurts(n)[1]
    return math.exp(sum(TG[i][1] * (math.log(S["hit"](w, TG[i][0][3], TG[i][0][4], TG[i][0][5]) / S["hit"](w, (), TG[i][0][4], TG[i][0][5])) - math.log(layer_(d, v, row, i))) for i in idx) / sum(TG[i][1] for i in idx))


pairs = {}
for u in sorted(set(U) & set(LB)):
    if not ours(u):
        continue
    arms = [(str(c.get("Name") or "primary"), str(c.get("Weapon")).lower(), holds(str(c.get("RequiresCondition") or "")), str(c.get("LocalOffset") or ""))
            for c in NOBAL.resolve(LB[u]).children if base(c.key) == "Armament" and c.get("Weapon") and today_heads(NOBAL, "nobal", str(c.get("Weapon")).lower())]
    for name, n, on, off in arms:
        if on:
            continue
        start = [m for s, m, o, f in arms if o and s == name and f == off] or [m for s, m, o, f in arms if o and s == name]
        atk = U[u]["attacker"]
        if start and n != start[0] and (n, atk) in W and (start[0], atk) in W:
            pairs.setdefault((start[0], n, atk), []).append(u)
