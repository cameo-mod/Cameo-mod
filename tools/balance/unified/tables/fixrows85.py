"""Step 8: the replacement rows for upgraded or elite weapons that were filed as cannons, and three rows whose weapons had been rebuilt.
Writes fix/rows85_fix.tsv and fix/rows85_fix.csv (with the reason of every row)."""
import collections, csv, math, pathlib, re, shutil, sys

from where import HERE
exec((HERE / "misclass85.py").read_text(encoding="utf-8").split('print("== (a) same warheads')[0])
starts = set()
for u in set(U) & set(LB):
    for c in NOBAL.resolve(LB[u]).children:
        if base(c.key) == "Armament" and c.get("Weapon") and holds(str(c.get("RequiresCondition") or "")):
            starts.add((str(c.get("Weapon")).lower(), U[u]["attacker"]))
fix, table_ = {}, []


def over(u, s, n):
    res = ratios(u, s, n)
    if not res:
        return None
    return (math.exp(sum(math.log(v[0]) for v in res.values()) / len(res)), math.exp(sum(math.log(v[1]) for v in res.values()) / len(res)), {k: round(v[1], 2) for k, v in res.items()})


def put(key, row, why, u=None, s=None):
    before = over(u, s, key[0]) if u else None
    old = W.get(key); W[key] = row; after = over(u, s, key[0]) if u else None
    if old:
        W[key] = old
    else:
        del W[key]
    fix[key] = row
    table_.append({"weapon": key[0], "attacker class": key[1], "row now": "none" if not old else f"{old['type']} / {old['delivery']} {old['factor']:g}", "row proposed": f"{row['type']} / {row['delivery']} {row['factor']:.6g}",
                   "over the start today": "" if not before else round(before[0], 2), "new now": "" if not before else round(before[1], 2), "new proposed": "" if not after else round(after[1], 2), "why": why})


# states filed as Cannon although they are the same weapon as their start (the start is not a cannon)
for (s, n, atk), us in sorted(pairs.items()):
    a, b = W[s, atk], W[n, atk]
    if b["delivery"] == "Cannon" and a["delivery"] != "Cannon" and proj(s) == proj(n) and tags(s) == tags(n) and n != "china_dragonfirestorm2":
        if (n, atk) in starts:
            continue
        if (n, atk) not in fix:
            put((n, atk), dict(a, factor=fit(n, a["type"], a["delivery"], a["row"])), "filed as cannon; the start's row, fitted on this weapon", us[0], s)
put(("usa_gunshiparty", "Economy and support"), dict(W["usa_gunshiparty", "Economy and support"], factor=fit("usa_gunshiparty", "Explosive", W["usa_gunshiparty", "Economy and support"]["delivery"], "Economy and support")), "800 rebuilt the weapon; the row was not fitted again")
for atk in ("Economy and support", "Defence"):
    r = W["usa_gecarpetnuke", atk]
    put(("usa_gecarpetnuke", atk), dict(r, factor=fit("usa_gecarpetnuke", r["type"], r["delivery"], r["row"])), "800 doubled the weapon's damage; the row was not fitted again")
put(("cyclonerocketslockon", "Artillery"), dict(W["cyclonerockets", "Artillery"]), "no row: locked-on rockets used the old damage")
with open(H / "rows85_fix.tsv", "w", encoding="utf-8", newline="\n") as h:
    for (n, atk), r in sorted(fix.items()):
        h.write("\t".join(["W", n, atk, str(round(r["factor"] * 1e6)), r["type"], r["delivery"], r["row"]]) + "\n")
with open(H / "rows85_fix.csv", "w", newline="", encoding="utf-8-sig") as h:
    w = csv.DictWriter(h, list(table_[0])); w.writeheader(); w.writerows(table_)
print("rows proposed:", len(fix), "| filed as cannon:", sum(t["why"].startswith("filed") for t in table_))
worse = [t for t in table_ if t["why"].startswith("filed") and t["new now"] != "" and t["new now"] < 0.95 * t["over the start today"]]
for t in table_:
    if not t["why"].startswith("filed") or t in worse:
        print("  ", t)
left = [t for t in table_ if t["why"].startswith("filed") and t["new proposed"] != "" and t["over the start today"] >= 0.999 and t["new proposed"] < 0.97]
print("cannon-filed rows still weaker than the start after the fix:", [(t["weapon"], t["new proposed"]) for t in left])
print("== challenge names with health")
for f in (TREE / "mods" / "cameo" / "rules" / "challenge.yaml",):
    for n in list(rs0.actors) if False else []:
        pass
    r_ = [a for a in NEW.actors if not a.startswith("^")]
    for a in r_:
        x = NEW.resolve(a)
        for c in x.children:
            if c.key.split("@")[0] == "Tooltip" and c.get("Name") and re.search(r"\d[\d.]* HP", str(c.get("Name"))):
                hp = hp_of(NEW, LN, a.lower()) if a.lower() in LN else None
                said = int(re.search(r"([\d.]+) HP", str(c.get("Name"))).group(1).replace(".", ""))
                if hp and hp != said:
                    old = hp_of(NOBAL, LB, a.lower()) if a.lower() in LB else None
                    print("  ", a, "|", c.get("Name"), "| health now", int(hp), "| without the balance", int(old or 0))
shutil.rmtree(MINI)
