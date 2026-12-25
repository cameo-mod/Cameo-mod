#!/usr/bin/env python3
"""Recompute the formula price of every ground unit in generals_prices.tsv from its five inputs and compare it with the column
"price before rounding". Needs only this file, generals_prices.tsv and price_constants.json.   python check_prices.py"""
import csv, json, math, pathlib

H = pathlib.Path(__file__).resolve().parent
C = json.load(open(H / "price_constants.json"))
p = C["parameters"]
n = close = 0
for r in csv.DictReader(open(H / "generals_prices.tsv", encoding="utf-8"), delimiter="\t"):
    if not r["offence"] or not r["price before rounding"]:
        continue
    z = (p[0] + p[1] * (math.log(float(r["offence"])) - C["off"]) + p[2] * (math.log(float(r["staying"])) - C["stay"])
         + p[3] * (math.log(max(float(r["range"]), 0.5)) - math.log(5)) + p[4] * (math.log(float(r["speed"])) - C["speed"]) + p[5] * math.log(float(r["share"])))
    price, recorded = math.exp(z), float(r["price before rounding"])
    n += 1
    close += abs(price / recorded - 1) <= 0.02
    if abs(price / recorded - 1) > 0.02:
        print(f"{r['unit']}: recomputed {price:.0f}, recorded {recorded:.0f}")
print(f"{close} of {n} ground units recomputed within 2% of the recorded price")
