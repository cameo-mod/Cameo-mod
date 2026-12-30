#!/usr/bin/env python3
"""The formula's parameters for defenses, aircraft and ships, read from the logs of the run that made their prices, so nobody types them in. Usage: py groups_model.py RUN_FOLDER   (from the project folder; writes Formula/model_groups.json)"""
import ast, csv, json, pathlib, re, sys
price = lambda f: {r["id"]: float(r["formula price"] or 0) for r in csv.DictReader(open(f, encoding="utf-8-sig"))}  # an empty price and 0 both mean none
G = pathlib.Path(sys.argv[1]); out = {"note": "price = exp(constant) x (offence / middle)^a x (staying power / middle)^b x range^c x speed^d, each group against its own middle and its own opponents; constants do not compare across groups. Version 5.1. 'units' is how many units a group was fitted on; the artillery ships are only 4, so do not price a new ship with that row."}
for g in ("defenses", "aircraft", "ships"): assert price(G / f"fair_{g}.csv") == price(f"Work/units/fair_{g}.csv"), f"the prices in use for {g} are not from {G}"
for k, f, h in (("defenses", "defenses.log", ""), ("attack aircraft", "aircraft.log", "ground-attack, "), ("fighters", "aircraft.log", "fighters, "), ("fleet", "ships.log", "fleet, "), ("artillery ships", "ships.log", "artillery ships, ")):
    d = ast.literal_eval(re.search("^" + h + r"leave one side out: (\{.*\})$", (G / f).read_text(encoding="utf-8"), re.M)[1]); out[k] = {"units": d["n"]} | {a: round(b, 6) for a, b in zip(d["terms"], d["p"])}
pathlib.Path("Formula/model_groups.json").write_text(json.dumps(out, indent=1), encoding="utf-8", newline="\n"); print({k: v for k, v in out.items() if k != "note"})
