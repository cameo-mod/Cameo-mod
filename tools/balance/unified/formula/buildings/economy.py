#!/usr/bin/env python3
"""Income of each side's refinery as bought and of one more harvester, on the same field for everybody.
Trip = load (capacity x BaleLoadDelay) + unload (capacity / BaleUnloadAmount x BaleUnloadDelay) + there and back at the harvester's speed on ore ground.
Ore at 25 a unit unless the side can only gather something else; every distance and value applies to all sides alike.
Not in it: queues at the refinery, walking between ore cells, upgrades, slaves (Yuri, Naxis, TKM: their workers are spawned, counted here from the spawner), docks that refuse a resource.
Usage: py economy.py --root TREE --inventory DIR    writes income.csv"""
import argparse, collections, csv, pathlib, sys
ap = argparse.ArgumentParser(); ap.add_argument("--root", required=True, type=pathlib.Path); ap.add_argument("--inventory", required=True, type=pathlib.Path); a = ap.parse_args()
sys.dont_write_bytecode = True; sys.stdout.reconfigure(encoding="utf-8"); sys.path.insert(0, str(a.root.resolve() / "tools/audit"))
import engine_rules; engine_rules.patch()  # noqa: E402,E702  read the rules as the engine does
from cameo_model import Model  # noqa: E402
m = Model(a.root.resolve()); rs = m.rs; low = {n.lower(): n for n in rs.actors}; base = lambda k: k.split("@")[0]
rd = lambda n: list(csv.DictReader(open(a.inventory / f"{n}.csv", encoding="utf-8-sig")))
world = rs.resolve(low["world"]); terrain = {c.get("Name"): {t.key: float(t.value) for t in (c.child("TerrainSpeeds").children if c.child("TerrainSpeeds") else [])} for c in world.children if "Locomotor" in base(c.key)}
player = rs.resolve(low["player"]); VALUE = {c.key: float(c.value) for c in next(x for x in player.children if x.key == "PlayerResources").child("ResourceValues").children}
f = lambda n, k, d: float(n.get(k) if n is not None and n.get(k) else d)
one = lambda r, t: next((c for c in r.children if base(c.key) == t), None)


def harvester(n, cells):
    r = rs.resolve(low[n.lower()]); h = one(r, "Harvester")
    if h is None: return None
    cap = f(one(r, "StoresResources"), "Capacity", 28); mv = one(r, "Mobile"); fly = one(r, "Aircraft"); sp = f(mv if mv is not None else fly, "Speed", 1)
    ground = terrain.get(mv.get("Locomotor"), {}).get("Ore", 100) / 100 if mv is not None else 1
    res = [t.strip() for t in (h.get("Resources") or "").split(",") if t.strip()]; what = "Ore" if "Ore" in res else (res[0] if res else "Ore")
    full = f(h, "FullyLoadedSpeed", 85) / 100
    ticks = cap * f(h, "BaleLoadDelay", 4) + -(-cap // f(h, "BaleUnloadAmount", 1)) * f(h, "BaleUnloadDelay", 4) + cells * 1024 / (sp * ground) * (1 + 1 / full)
    c = one(r, "Valued"); return dict(cap=cap, what=what, load=cap * VALUE.get(what, 25), ticks=ticks, minute=cap * VALUE.get(what, 25) / ticks * 1500, cost=f(c, "Cost", 0), hp=f(one(r, "Health") or one(r, "GeneralsHealth"), "HP", 0), speed=sp)


rows = []
sides = [r["side"] for r in rd("sides")]; items = {t: rd(t) for t in ("buildings", "units")}
for s in sides:
    ref = [b for b in items["buildings"] if b["costed for"] == s and any(base(c.key) in ("Refinery", "GeneralsRefinery") for c in rs.resolve(low[b["id"].lower()]).children)]
    ref += [u for u in items["units"] if u["id"] == "yuri_slaveminer" and s == "yuri"]
    ref.sort(key=lambda b: ("oil" in b["id"], float(b["cost"] or 0)))
    if not ref: rows.append({"side": s, "note": "no refinery found"}); continue
    b = ref[0]; r = rs.resolve(low[b["id"].lower()]); free = collections.Counter()
    for c in r.children:
        if base(c.key) in ("FreeActor", "FreeActorWithDelivery") and "DEBUG" not in str(c.get("Actor")).upper(): free[c.get("Actor")] += 1
        if base(c.key) == "SlaveMinerSpawnerMaster" and "upg" not in (c.get("PauseOnCondition") or ""):
            for x in (c.get("Actors") or "").split(","): free[x.strip()] += 1
    row = {"side": s, "refinery": b["name"], "refinery cost": float(b["cost"]), "comes with": ", ".join(f"{n} x {k}" for k, n in free.items())}
    for cells in (6, 12, 20):
        row[f"credits a minute, {cells} cells away"] = round(sum(n * harvester(k, cells)["minute"] for k, n in free.items() if k.lower() in low and harvester(k, cells)))
    gather = [u for u in items["units"] if u["costed for"] == s and one(rs.resolve(low[u["id"].lower()]), "Harvester") is not None]
    if gather:
        g = min(gather, key=lambda u: float(u["cost"])); h = harvester(g["id"], 12)
        row |= {"extra harvester": g["name"], "its cost": h["cost"], "its health": h["hp"], "credits a trip": h["load"], "trip seconds at 12 cells": round(h["ticks"] / 25, 1), "credits a minute each": round(h["minute"]), "minutes to pay for itself": round(h["cost"] / h["minute"], 2)}
    row["minutes for the refinery to pay for itself"] = round(row["refinery cost"] / row["credits a minute, 12 cells away"], 2) if row["credits a minute, 12 cells away"] else None
    rows.append(row)
with open(a.inventory / "income.csv", "w", newline="", encoding="utf-8-sig") as h:
    w = csv.DictWriter(h, list(dict.fromkeys(k for r in rows for k in r))); w.writeheader(); w.writerows(rows)
for r in sorted(rows, key=lambda r: r.get("minutes for the refinery to pay for itself") or 99): print(*[r.get(k, "") for k in ("side", "refinery cost", "comes with", "credits a minute, 12 cells away", "minutes for the refinery to pay for itself", "extra harvester", "its cost", "credits a trip", "trip seconds at 12 cells", "credits a minute each", "minutes to pay for itself", "note")], sep=" | ")
