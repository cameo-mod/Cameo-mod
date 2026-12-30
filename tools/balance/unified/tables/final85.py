"""Step 8, helpers: the damage of a state weapon over its start, today and new, per kind of target."""
import math


def fp_of(u):
    return fire_mult(NEW, u, LN)


def ratios(u, s, n):
    res = {}
    for kind, ts in CLASSES.items():
        tl, nl = [], []
        for t, types in ts:
            hp = hp_of(NEW, LN, t); (cs, bs), (cn, bn) = cycle(s), cycle(n); fp = fp_of(u)
            a0, a1 = today(NOBAL, "nobal", s, arm(t), types, hp) * bs / cs, today(NOBAL, "nobal", n, arm(t), types, hp) * bn / cn
            b0, b1 = volley(NEW, LN, TAB_NEW, u, s, t, types, hp, bs, fp), volley(NEW, LN, TAB_NEW, u, n, t, types, hp, bn, fp)
            if a0 > 0 and a1 > 0 and b0 and b1:
                tl.append(math.log(a1 / a0)); nl.append(math.log((b1 / cn) / (b0 / cs)))
        if tl:
            res[kind] = (math.exp(sum(tl) / len(tl)), math.exp(sum(nl) / len(nl)))
    return res
