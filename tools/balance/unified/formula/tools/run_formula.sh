#!/bin/bash
# The whole formula, from unit words to the side test. Run from any folder, with TREE set to your Cameo-mod checkout: TREE=/path/to/Cameo-mod bash tools/run_formula.sh in Git Bash. One heavy step at a time: some need several GB of memory. FIT=0 keeps the stored tables (inputs/tables.json) and words and gives only weapons that are new to them a factor.
set -eE -o pipefail; trap 'echo "STOPPED: a step failed or ran out of time (line $LINENO of $(basename "$0")). Results after this point are missing." >&2' ERR
PY="$(command -v py || command -v python3 || command -v python)"; export PYTHONDONTWRITEBYTECODE=1 OPENBLAS_NUM_THREADS=8; T="$(cd "$(dirname "$0")" && pwd)"; S=work/scratch; R="${TREE:?set TREE to your Cameo-mod checkout}"; I=work/inventory; F=work/formula; A=(--root "$R" --inventory $I)
mkdir -p "$S" $F $I
if [ ! -f $I/units.csv ]; then timeout 1500 "$PY" "$T/engine_rules.py" --run "$R/tools/balance/extract_stats.py" --output-dir "$S/ledger" > /dev/null; timeout 1500 "$PY" "$T/build_inventory.py" --root "$R" --ledgers "$S/ledger" --out $I > /dev/null; timeout 1500 "$PY" "$T/unit_profile.py" --root "$R" --inventory $I > /dev/null; fi
# who can build what, for the side test (OLD_ROSTERS=1 makes the side test ignore it)
timeout 600 "$PY" "$T/rosters.py" --root "$R" --inventory $I | tail -1
timeout 600 "$PY" "$T/../buildings/order_prices.py" --inventory $I --out $I/order_prices.csv | sed -n 1p
if [ "${FIT:-1}" != 1 ]; then [ -f $F/tables.json ] || cp "$T/../../inputs/tables.json" $F/; [ -f $I/three_words.csv ] || cp "$T/../../inputs/inventory_upstream_only/three_words.csv" $I/; fi
if [ "${FIT:-1}" = 1 ]; then timeout 750 "$PY" "$T/three_words.py" "${A[@]}" | sed -n 1p; timeout 300 "$PY" "$T/layer_shares.py" --inventory $I > "$S/shares.txt"; timeout 1000 "$PY" "$T/fit_tables.py" "${A[@]}" --out $F/tables.json > "$S/fit.txt"; grep -E "explained|averages|target" "$S/fit.txt"; cp $F/tables.json $F/tables_rows.json; timeout 3000 "$PY" "$T/fit_tables.py" "${A[@]}" --frozen $F/tables_rows.json --out $F/tables.json | tail -1; fi
timeout 300 "$PY" "$T/bands.py" --root "$R" --inventory $I --out $F/bands.csv > /dev/null
for d in 1.0 0.5 2.5; do timeout 1000 "$PY" "$T/fight_sim.py" "${A[@]}" --tables $F/tables.json --armor 10 --density $d --save "$S/grid_$d.pkl" | tail -1; done
timeout 4000 "$PY" "$T/mixed_prices.py" --grid "$S/grid_1.0.pkl" --out $F/mixed_prices_1.0.csv | tail -1 | cut -c1-200
timeout 1400 "$PY" "$T/fair_prices.py" --grid "$S/grid_1.0.pkl" --mixed $F/mixed_prices_1.0.csv --out $F/fair_prices_1.0.csv | tail -2
timeout 450 "$PY" "$T/price_formula.py" --grid "$S/grid_1.0.pkl" --even $F/fair_prices_1.0.csv --out $F/formula_prices.csv > "$S/formula.txt"; grep -E "^chosen|^built|^HELD|^today" "$S/formula.txt"
for d in 1.0 0.5 2.5; do echo "bunching $d, prices from bunching 1.0"; timeout 1000 "$PY" "$T/side_test.py" --grid "$S/grid_$d.pkl" --even $F/fair_prices_1.0.csv --formula $F/formula_prices.csv --out $F/side_test_$d.csv | grep "one against one"; done
