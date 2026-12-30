#!/bin/bash
# Collects the results of the formula runs into a folder laid out like ../inputs, which the scripts in ../tables read. Run in the folder that has work/ (and building_prices.csv from run_buildings.sh; without it the stored building prices are taken).
# Usage: bash collect.sh OUT
set -e; T="$(cd "$(dirname "$0")" && pwd)"; I="$T/../inputs"; O="${1:?usage: collect.sh OUT}"; PY="$(command -v py || command -v python3 || command -v python)"
mkdir -p "$O/results" "$O/inventory" "$O/inventory_upstream_only"; cp work/formula/{new_numbers_complete,new_defenses,new_aircraft,new_ships}.csv work/inventory/order_prices.csv "$O/results/"
if [ -f building_prices.csv ]; then cp building_prices.csv "$O/results/"; else echo "NOTE: no building_prices.csv here, the stored one is used" >&2; cp "$I/results/building_prices.csv" "$O/results/"; fi
cp work/formula/tables.json "$O/"; for f in "$I"/inventory_upstream_only/*.csv; do cp "work/inventory/$(basename "$f")" "$O/inventory_upstream_only/"; done; cp "$I"/inventory/*.csv "$O/inventory/"
"$PY" "$T/join.py" "$O/results" "$O/numbers"
