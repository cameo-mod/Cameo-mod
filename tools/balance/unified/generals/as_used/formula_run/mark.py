"""Side test of the formula on the Generals: how often each side's units win at equal money, and which units the formula misses."""
import csv, pickle, collections, numpy as np
r = lambda f: {x["id"]: x for x in csv.DictReader(open(f, encoding="utf-8-sig"))}
F, E, M = r("formula.csv"), r("fair.csv"), r("mixed.csv"); G = r("generals_words.csv"); W = r("invG/three_words.csv"); UP = r("invG/unit_profile.csv")
GS = ("usa", "china", "gla"); ids = [i for i in F if F[i]["side"] in GS]
q = np.array([float(F[i]["formula price"]) / float(F[i]["even price"]) for i in ids]); a = np.abs(np.log(q)); w = lambda z, m=None: float((a[m if m is not None else slice(None)] <= np.log(1 + z)).mean())
print(f"MARK 1: {len(ids)} Generals ground units judged; within 15% of fair price: {int((a <= np.log(1.15)).sum())} = {w(.15):.0%} (need 80%) -> {'PASS' if w(.15) >= .8 else 'FAIL'}")
print(f"  within 25% {w(.25):.0%}, within 50% {w(.5):.0%}, typical miss x{np.exp(np.median(a)):.2f}, formula / fair middle {np.exp(np.median(np.log(q))):.2f}")
for s in GS: m = np.array([F[i]["side"] == s for i in ids]); print(f"  {s}: {m.sum()} units, within 15% {w(.15, m):.0%}, middle ratio {np.exp(np.median(np.log(q[m]))):.2f}")
T = {x["side"]: x for x in csv.DictReader(open("side_test_gen.csv", encoding="utf-8-sig"))}
for s in GS:
    print(f"MARK 2: {s} one against one at formula prices {T[s]['one against one, formula, wins %']}% (need 45-55) | at fair prices {T[s]['one against one, even, wins %']}% | today {T[s]['one against one, today, wins %']}%")
t = np.array([float(F[i]["price today"]) / float(F[i]["even price"]) for i in ids]); t /= np.exp(np.mean(np.log(t))); print(f"today's prices within 15% of fair (same level): {(np.abs(np.log(t)) <= np.log(1.15)).mean():.0%}")
S = {x: np.abs(np.log(float(M[x]["mixed price"] if "mixed price" in M[x] else 1))) for x in []}
s = np.array([float(E[i]["solo price"]) / float(E[i]["mixed price"]) for i in ids]); print(f"Generals solo vs mixed within 15%: {(np.abs(np.log(s)) <= np.log(1.15)).mean():.0%}, over 2x apart {(np.abs(np.log(s)) > np.log(2)).sum()}")
unj = [i for i, g in G.items() if g["kind"] == "unit" and UP.get(i, {}).get("group") in ("infantry", "vehicles") and i not in ids]
print("Generals ground units not judged:", len(unj), collections.Counter(G[i]["class group"] for i in unj))
rows = sorted(({"id": i, "side": F[i]["side"], "class group": F[i]["class group"], "today": F[i]["price today"], "solo": E[i]["solo price"], "mixed": E[i]["mixed price"], "fair": F[i]["even price"], "formula": F[i]["formula price"], "formula / fair": F[i]["formula / even"], "mixed edge left": M[i]["average result"], "words sure": G[i]["how sure"]} for i in ids), key=lambda z: -abs(np.log(float(z["formula / fair"]))))
with open("generals_prices.csv", "w", newline="", encoding="utf-8-sig") as h: z = csv.DictWriter(h, list(rows[0])); z.writeheader(); z.writerows(rows)
for z in rows: 
    if abs(np.log(float(z["formula / fair"]))) > np.log(1.15): print("  miss", z["id"], z["class group"], z["formula / fair"], "today", z["today"], "solo", z["solo"], "mixed", z["mixed"], "formula", z["formula"], z["words sure"])
