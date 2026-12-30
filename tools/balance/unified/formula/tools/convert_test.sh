#!/bin/bash
# What does each limit of apply_formula.py cost the sides? Usage: convert_test.sh NAME PASSES [apply_formula flags]   (from any folder, with TREE set to your Cameo-mod checkout: TREE=/path/to/Cameo-mod bash tools/convert_test.sh; writes only to scratch)
set -eE -o pipefail; trap 'echo "STOPPED: a step failed or ran out of time (line $LINENO of $(basename "$0")). Results after this point are missing." >&2' ERR
PY="$(command -v py || command -v python3 || command -v python)"; export PYTHONDONTWRITEBYTECODE=1 OPENBLAS_NUM_THREADS=6; T="$(cd "$(dirname "$0")" && pwd)"; S=work/scratch; I=work/inventory; F=work/formula; N="$1"; P="$2"; shift 2; O="$S/ct_$N.csv"; G="$S/ct_$N.pkl"
A=(--inventory $I --tables $F/tables.json --formula $F/formula_prices.csv --bands $F/bands.csv --out "$O" "$@")
grid() { timeout 1400 "$PY" "$T/fight_sim.py" --root "$TREE" --inventory $I --tables $F/tables.json --armor 10 --numbers "$O" --save "$G" > /dev/null; }
[ -f $F/counted_once.json ] || timeout 1000 "$PY" "$T/counted_once.py" > /dev/null
timeout 300 "$PY" "$T/apply_formula.py" "${A[@]}" > /dev/null
for n in $(seq 1 $P); do grid; timeout 450 "$PY" "$T/price_formula.py" --grid "$G" --even $F/fair_prices_1.0.csv --out "$S/ct_${N}_now.csv" --predict; timeout 300 "$PY" "$T/apply_formula.py" "${A[@]}" --now "$S/ct_${N}_now.csv" | grep "^before" | sed "s/^/$N: /"; done
grid; timeout 1400 "$PY" "$T/side_test.py" --grid "$G" --even $F/fair_prices_1.0.csv --formula $F/formula_prices.csv --out "$S/ct_${N}_sides.csv" | grep "^today" | sed "s/^today  /$N:/"; rm -f "${G:?}"
if [ -n "$KEEP" ]; then cp "$O" "$F/new_numbers_$N.csv"; cp "$S/ct_${N}_sides.csv" "$F/side_test_$N.csv"; fi
