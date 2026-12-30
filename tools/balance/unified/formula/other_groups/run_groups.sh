#!/bin/bash
# Prices and numbers for defenses, aircraft and ships. Run after run_formula.sh and complete_set.sh, in the same folder (it reads work/inventory, work/scratch/grid_1.0.pkl, work/formula/tables.json and counted_once.json), with TREE set to a checkout.
# Needs Python with numpy and scipy, and rustc: battle.rs is the mixed-army battle, compiled because it is slow in Python. The scripts find each other by the folder layout below.
set -eE -o pipefail; trap 'echo "STOPPED: a step failed (line $LINENO of $(basename "$0"))" >&2' ERR
export PYTHONDONTWRITEBYTECODE=1 OPENBLAS_NUM_THREADS=8 PYTHONIOENCODING=utf-8; : "${TREE:?set TREE to your Cameo-mod checkout}"; T="$(cd "$(dirname "$0")" && pwd)"; W="$PWD/work"; L="$W/groups"; R="$L/Work/units/groups"
mkdir -p "$R" "$L/Inventory/upstream_only" "$L/Formula"; cp "$W"/inventory/*.csv "$L/Inventory/upstream_only/"; cp "$T"/*.py "$T/battle.rs" "$R/"; mv "$R/sorties.py" "$L/Work/units/"; cp "$T/charge_rows.json" "$L/"
cp "$W/formula/tables.json" "$R/"; cp "$W/formula/tables.json" "$W/formula/counted_once.json" "$L/Formula/"; cp "$W/scratch/grid_1.0.pkl" "$R/ground_grid.pkl"
# FROZEN=1 takes the ground prices the shipped numbers were made with, otherwise this run's own
if [ "${FROZEN:-0}" = 1 ]; then cp "$T/ground_fair.csv" "$T/ground_mixed.csv" "$R/"; else cp "$W/formula/fair_prices_1.0.csv" "$R/ground_fair.csv"; cp "$W/formula/mixed_prices_1.0.csv" "$R/ground_mixed.csv"; fi
cd "$R"; rustc -O -C target-cpu=native --crate-type cdylib battle.rs -o battle.dll  # solve.py loads the library by this name on every system
PY="$(command -v py || command -v python3 || command -v python)"
timeout 1500 "$PY" -u grid.py; timeout 600 "$PY" -u air_factor.py; timeout 1500 "$PY" -u run_defenses.py | tee defenses.log; timeout 1500 "$PY" -u run_aircraft.py | tee aircraft.log; timeout 1500 "$PY" -u run_ships.py | tee ships.log; "$PY" finish.py
cp fair_defenses.csv fair_aircraft.csv fair_ships.csv "$L/Work/units/"; cd "$L"; "$PY" Work/units/groups/groups_model.py Work/units/groups;
back() { cp Formula/new_defenses.csv Formula/new_aircraft.csv Formula/new_ships.csv Formula/model_groups.json "$W/formula/"; }
"$PY" Work/units/groups/apply_groups.py > /dev/null; back
# units whose shots hit more often than the fights count keep today's numbers: list them again now that these three files exist, then apply once more
(cd "$W/.." && rm -f work/formula/counted_once.json && "$PY" "$T/../tools/counted_once.py" > /dev/null); cp "$W/formula/counted_once.json" Formula/; "$PY" Work/units/groups/apply_groups.py; back
