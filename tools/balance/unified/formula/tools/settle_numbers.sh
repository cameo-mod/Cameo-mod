#!/bin/bash
# New prices, health and damage, corrected until each unit is worth what it costs. Run after run_formula.sh, from any folder, with TREE set to your Cameo-mod checkout: TREE=/path/to/Cameo-mod bash tools/settle_numbers.sh. One heavy step at a time.
set -eE -o pipefail; trap 'echo "STOPPED: a step failed or ran out of time (line $LINENO of $(basename "$0")). Results after this point are missing." >&2' ERR
PY="$(command -v py || command -v python3 || command -v python)"; export PYTHONDONTWRITEBYTECODE=1 OPENBLAS_NUM_THREADS=8; T="$(cd "$(dirname "$0")" && pwd)"; S=work/scratch; I=work/inventory; F=work/formula; G="$S/grid_new.pkl"; A=(--inventory $I --tables $F/tables.json --formula $F/formula_prices.csv --bands $F/bands.csv --out $F/new_numbers.csv)
grid() { timeout 1000 "$PY" "$T/fight_sim.py" --root "$TREE" --inventory $I --tables $F/tables.json --armor 10 --density ${2:-1.0} --numbers $F/new_numbers.csv --save "$1" > /dev/null; }
[ -f $F/counted_once.json ] || timeout 1000 "$PY" "$T/counted_once.py" > /dev/null
timeout 300 "$PY" "$T/apply_formula.py" "${A[@]}" > /dev/null
for n in $(seq 1 ${PASSES:-3}); do grid "$G"; timeout 300 "$PY" "$T/price_formula.py" --grid "$G" --even $F/fair_prices_1.0.csv --out "$S/now.csv" --predict; timeout 300 "$PY" "$T/apply_formula.py" "${A[@]}" --now "$S/now.csv" | grep -E "^before this pass|^health and damage"; done
grid "$G"; timeout 1000 "$PY" "$T/side_test.py" --grid "$G" --even $F/fair_prices_1.0.csv --formula $F/formula_prices.csv --out $F/side_test_new_numbers.csv | grep -E "^today" | sed 's/^today  /new numbers/'
