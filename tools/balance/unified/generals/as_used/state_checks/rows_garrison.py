"""The rows that make a carrier's passenger gun hit like its soldier's own gun: inside takes the kind of row of outside, the factor
moved to the carrier's damage level. Writes rows_garrison.tsv."""
import math, pathlib, sys

H = pathlib.Path(__file__).resolve().parent
exec((H / "garr_compare.py").read_text(encoding="utf-8").split("rows = []")[0])
PAIRS = [("usa_firebase", "usa_rangermggarrison", "usa_ranger", "usa_rangermg"), ("usa_humvee", "usa_rangermggarrison", "usa_ranger", "usa_rangermg"),
         ("usa_firebase", "usa_missiledefendergarrisoned", "usa_missiledefender", "usa_missiledefenderag"), ("usa_humvee", "usa_missiledefendergarrisoned", "usa_missiledefender", "usa_missiledefenderag"),
         ("china_helix", "china_tankhunteroverlord", "china_tankhunter", "china_tankhuntermissile")]
gm = lambda x: math.exp(sum(map(math.log, x.values())) / len(x))
out, old = [], {}
for h, wi, s, wo in PAIRS:
    hc, sc = bal.U[h]["attacker"], bal.U[s]["attacker"]
    src = bal.W[wo, sc]; old[wi, hc] = bal.W[wi, hc]
    bal.W[wi, hc] = dict(src, factor=src["factor"] * bal.U[s]["factor"] / bal.U[h]["factor"])
    want = gm(compare(h, wi, s, wo, False))
    if abs(want - 1) > .02 and h == "usa_firebase":          # another gun today: the soldier's kind, and the garrisoned Fire Base keeps today's gain
        states = [(st, now) for _l, st, now, g in bal.states(h) if wi in now and "loaded" not in g]
        def gain():
            r = [bal.ratios(h, st, now, T) for st, now in states]
            return math.exp(sum(math.log(bal.overall(x, 1) / bal.overall(x, 0)) for x in r) / len(r))
        lo, hi = .05, 20.0
        for _ in range(16):
            m = math.sqrt(lo * hi)
            bal.W[wi, hc] = dict(src, factor=m)
            lo, hi = (m, hi) if gain() < 1 else (lo, m)
        bal.W[wi, hc] = dict(src, factor=hi)
        for st, now in states:
            x = bal.ratios(h, st, now, T)
            print(f"   fire base with {now.count(wi)} missile defender(s): over the empty one today {bal.overall(x, 0):.2f}, with the row {bal.overall(x, 1):.2f}")
    elif abs(want - 1) > .02:                                # the Humvee carries the same garrison missile: as strong per hit as the Fire Base's
        bal.W[wi, hc] = dict(src, factor=bal.W[wi, bal.U["usa_firebase"]["attacker"]]["factor"] * bal.U["usa_firebase"]["factor"] / bal.U[h]["factor"])
    r = bal.W[wi, hc]
    out.append((wi, hc, r))
    t, n = compare(h, wi, s, wo, False), compare(h, wi, s, wo, True)
    ps = compare(h, wi, s, wo, True, True)
    print(f"{h} {wi} vs {s} {wo}: per hit today {gm(t):.2f}, now {gm(compare_old) if False else 0:.0f}" if False else
          f"{h} {wi} vs {s}: per hit today {gm(t):.2f}, with the row {gm(n):.2f} {({k: round(v, 2) for k, v in n.items()})}, a second {gm(ps):.2f} | {old[wi, hc]['delivery']} {round(old[wi, hc]['factor'] * 1e6)} -> {r['delivery']} {round(r['factor'] * 1e6)}")
with open(H / "rows_garrison.tsv", "w", encoding="utf-8", newline="\n") as f_:
    for wn, atk, r in out:
        f_.write("\t".join(["W", wn, atk, str(round(r["factor"] * 1e6)), r["type"], r["delivery"], r["row"]]) + "\n")
for h in ("usa_firebase_e1", "usa_firebase_e3", "usa_humvee_bot1", "china_leanghelix"):
    wi, s, wo = ("china_tankhunteroverlord", "china_tankhunter", "china_tankhuntermissile") if "helix" in h else ("usa_rangermggarrison", "usa_ranger", "usa_rangermg")
    print(f"   {h}: {wi} per hit over the soldier's {gm(compare(h, wi, s, wo, True)):.2f} (its own damage level {bal.U[h]['factor']:g})")
