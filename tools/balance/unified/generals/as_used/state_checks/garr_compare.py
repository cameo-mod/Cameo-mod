"""Inside against outside: a soldier's gun fired from a garrison against its own gun, per hit and per second, today and with the balance."""
import csv, math, pathlib, sys

H = pathlib.Path(__file__).resolve().parent
exec((H / "garr_scan.py").read_text(encoding="utf-8").split('print(len(findings)')[0])
T = bal.targets()


def per_hit(unit, wn, t, types, balance):
    """one shot against one target"""
    if not balance:
        return bal.today(wn, t, types)
    row = bal.W.get((wn, bal.U[unit]["attacker"])) if unit in bal.U else None
    if not row:
        return bal.today(wn, t, types)                      # no row: the old damage, as the game does it
    return bal.new(unit, wn, t, types, 1, bal.firepower(unit), row)


def compare(u_in, w_in, u_out, w_out, balance, second=False):
    """geometric mean over targets both hurt, per kind: inside over outside"""
    out = {}
    for kind, picks in T.items():
        r = []
        for t, types in picks:
            a, b = per_hit(u_in, w_in, t, types, balance), per_hit(u_out, w_out, t, types, balance)
            if second:
                (c1, n1), (c2, n2) = bal.cycle(w_in), bal.cycle(w_out)
                a, b = a * n1 / c1, b * n2 / c2
            if a > 0 and b > 0:
                r.append(math.log(a / b))
        if r and len(r) >= len(picks) / 4:
            out[kind] = math.exp(sum(r) / len(r))
    return out


def mean(x):
    return math.exp(sum(map(math.log, x.values())) / len(x)) if x else None


rows = []
for s, extra, ins, out in findings:
    if s not in bal.U:
        continue                                            # not in the table: old damage inside and out
    for wi in ins:
        wo = min(out, key=lambda w: abs(math.log(mean(compare(s, wi, s, w, False)) or 9)))
        t_hit, t_sec = compare(s, wi, s, wo, False), compare(s, wi, s, wo, False, True)
        b_hit, b_sec = compare(s, wi, s, wo, True), compare(s, wi, s, wo, True, True)
        rows.append(dict(shooter=s, carrier="(any it rides in)", condition=" ".join(extra), inside=wi, outside=wo, today_hit=mean(t_hit), today_sec=mean(t_sec), new_hit=mean(b_hit), new_sec=mean(b_sec),
                         kinds="; ".join(f"{k} {t_hit.get(k, 0):.2f}>{v:.2f}" for k, v in b_hit.items())))

# carriers' own guns that wait for passengers
cargo_tokens = {str(c.get("Condition")) for a in actors for c in actor(a).children if base(c.key) == "GrantExternalConditionToTransport" and c.get("Condition")}
riders = [a for a in actors if trait(a, "Passenger") and a in bal.U]
rider_guns = {(a, w) for a in riders for n, w, need, _p in arms(a) if n in own_names(a) and n != "garrisoned" and not need and hurts(w)}
for h in sorted(actors):
    if h not in bal.U or not trait(h, "Cargo"):
        continue
    tokens = set(cargo_tokens)
    for c in actor(h).children:
        if base(c.key) == "Cargo":
            if c.get("LoadedCondition"):
                tokens.add(str(c.get("LoadedCondition")))
            for x in c.children:
                if x.key == "PassengerConditions":
                    tokens |= {str(y.value) for y in x.children}
    seen = set()
    for n, w, need, _p in arms(h):
        if not need or not hurts(w) or w in seen or n not in own_names(h):
            continue
        used = {t for t in tokens if t and __import__("re").search(r"(?<![\w\-])" + __import__("re").escape(t) + r"(?![\w\-])", need)}
        negated = __import__("re").findall(r"!\s*([A-Za-z_][\w\-]*)", need)
        if not used or all(t in negated for t in used):
            continue
        seen.add(w)
        # the soldier whose own gun does the same today, among those the carrier takes
        best = None
        for s, wo in rider_guns:
            m = compare(h, w, s, wo, False)
            if len(m) >= 2 and all(abs(v - 1) < .02 for v in m.values()):
                sm = compare(h, w, s, wo, False, True)
                key = (abs(math.log(mean(sm))), "ranger" not in s, len(s), s)
                if best is None or key < best[0]:
                    best = (key, s, wo)
        rows_key = dict(shooter="", carrier=h, condition=need[:80], inside=w)
        if best is None:
            rows.append(rows_key | dict(outside="(no soldier's gun is the same)", today_hit=None, today_sec=None, new_hit=None, new_sec=None, kinds=""))
            continue
        _k, s, wo = best
        t_hit, t_sec = compare(h, w, s, wo, False), compare(h, w, s, wo, False, True)
        b_hit, b_sec = compare(h, w, s, wo, True), compare(h, w, s, wo, True, True)
        rows.append(dict(rows_key, shooter=s, outside=wo, today_hit=mean(t_hit), today_sec=mean(t_sec), new_hit=mean(b_hit), new_sec=mean(b_sec),
                         kinds="; ".join(f"{k} {t_hit.get(k, 0):.2f}>{v:.2f}" for k, v in b_hit.items())))
with open(H / f"garrison_{TREE.name}.csv", "w", newline="", encoding="utf-8-sig") as h_:
    w_ = csv.DictWriter(h_, list(rows[0])); w_.writeheader(); w_.writerows(rows)
f = lambda x: "-" if x is None else f"{x:.2f}"
for r in rows:
    off = r["new_hit"] is not None and abs(math.log(r["new_hit"] / r["today_hit"])) > .03
    print("OFF " if off else "ok  " if r["new_hit"] is not None else "own ", r["carrier"], "|", r["shooter"], "|", r["inside"], "vs", r["outside"], "| per hit today", f(r["today_hit"]), "new", f(r["new_hit"]), "| per second", f(r["today_sec"]), f(r["new_sec"]), "|", r["condition"][:40])
