"""Step 8b: the Conscript's factor that keeps a volley on infantry as it was, by bisection over every infantry of the 26 factions.
Writes fix/conscript_factor.txt (in millionths); step 9 types this number."""
from where import HERE
exec((HERE / "states85.py").read_text(encoding="utf-8"))
U, W, TT = TAB_NEW
print("== Conscript: the factor that keeps a volley on infantry as it was")
import math  # noqa: E402
inf = [u for u in sorted(set(U) & set(LN) & set(LO) & set(TAB_OLD[0])) if U[u]["types"] == ["Infantry"] and ours(u) and hp_of(NEW, LN, u)]
K = ("ra1_soviets_ak47conscript_rifle", U["ra1_soviets_ak47conscript"]["attacker"])
now = W[K]["factor"]


def ratios(f, targets, types):
    W[K] = dict(W[K], factor=f); out = []
    for t in targets:
        hp = hp_of(NEW, LN, t)
        n_ = volley(NEW, LN, TAB_NEW, "ra1_soviets_ak47conscript", K[0], t, types, hp, shots_of(NEW, "ra1_soviets_ak47conscript", LN, K[0]), fire_mult(NEW, "ra1_soviets_ak47conscript", LN))
        o_ = volley(OLDR, LO, TAB_OLD, "ra1_soviets_ak47conscript", K[0], t, types, hp, shots_of(OLDR, "ra1_soviets_ak47conscript", LO, K[0]), fire_mult(OLDR, "ra1_soviets_ak47conscript", LO))
        if n_ and o_:
            out.append(n_ / o_)
    W[K] = dict(W[K], factor=now)
    return sorted(out)


gm = lambda xs: math.exp(sum(map(math.log, xs)) / len(xs))
lo, hi = now * 0.5, now * 1.2
for _ in range(40):
    m = (lo + hi) / 2
    lo, hi = (m, hi) if gm(ratios(m, inf, {"Ground", "Infantry"})) < 1 else (lo, m)
veh = [u for u in sorted(set(U) & set(LN) & set(LO) & set(TAB_OLD[0])) if U[u]["types"] == ["Vehicle"] and ours(u) and hp_of(NEW, LN, u)]
for label, f in (("as it is", now), ("fitted on infantry", hi)):
    a, b = ratios(f, inf, {"Ground", "Infantry"}), ratios(f, veh, {"Ground", "Vehicle"})
    r = ratios(f, ["ra1_soviets_rocketsoldier"], {"Ground", "Infantry"})[0]
    print(f"   {label} {f:.6f}: infantry mean {gm(a):.3f} ({a[0]:.3f} to {a[-1]:.3f}), rocket soldier {r:.3f}, vehicles mean {gm(b):.3f}")
(H / "conscript_factor.txt").write_text(str(round(hi * 1e6)), encoding="utf-8"); shutil.rmtree(MINI)
