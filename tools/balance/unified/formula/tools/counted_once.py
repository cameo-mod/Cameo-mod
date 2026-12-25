#!/usr/bin/env python3
"""Units whose main weapons hit more often than the fight model counts: beams that hit several times a shot, shells that break into more shells. They keep today's numbers. Usage: py counted_once.py   (from the project folder; writes work/formula/counted_once.json)"""
import sys,csv,json,pathlib
R=pathlib.Path(__import__("os").environ["TREE"]).resolve(); sys.path[:0]=[str(pathlib.Path(__file__).resolve().parent),str(R/"tools/audit"),str(R/"tools/balance")]
import engine_rules; engine_rules.patch()
from cameo_model import Model; import effective_damage as ed
rs=Model(R).rs; rd=lambda f:list(csv.DictReader(open(f,encoding="utf-8-sig"))); P={r["id"]:r for r in rd("work/inventory/unit_profile.csv")}; out={}
for f in ("new_numbers","new_defenses","new_aircraft","new_ships"):
    src = pathlib.Path(f"work/formula/{f}.csv")
    if not src.exists(): src = pathlib.Path("work/formula/formula_prices.csv") if f == "new_numbers" else None  # first run: the ground units are known, the other groups are not
    for r in (rd(src) if src else []):
        for n in {x.split(" (")[0] for x in (P.get(r["id"],{}).get("weapons") or "").split(", ") if x}:
            w=rs.resolve_weapon(n)
            if w is None: continue
            try: m=ed.projectile_impact_multiplier(w)
            except Exception as e: m=1
            pj=w.child("Projectile"); pt=pj.value if pj is not None else ""; cl=[str(c.value) for c in w.children if c.key.startswith("Warhead") and str(c.value) in("FireCluster","FireShrapnel","FireFragment","FireRadius")]
            if m>1.01 or pt in("PlasmaBeam","AreaBeam","LinearPulse","WarheadTrailProjectile") or cl: out[r["id"]]=[f,n,pt,round(float(m),2),cl,r.get("applied",""),r.get("damage factor","")]
for k,v in out.items(): print(k,v)
json.dump({k:("beam that hits several times a shot" if not v[4] else "shell that breaks into more shells") for k,v in out.items()},open("work/formula/counted_once.json","w"),indent=1); print(len(out),"units;",sum(bool(v[5]) for v in out.values()),"of them changed today")
