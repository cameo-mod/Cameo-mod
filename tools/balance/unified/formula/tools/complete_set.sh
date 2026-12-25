#!/bin/bash
# The complete number set: units the "stop and ask" rule holds back are changed in full, and units whose hits are counted for certain are in. Run after run_formula.sh, from any folder, with TREE set to your Cameo-mod checkout: TREE=/path/to/Cameo-mod bash tools/complete_set.sh.
set -e; T="$(cd "$(dirname "$0")" && pwd)"
KEEP=1 bash "$T/convert_test.sh" complete ${PASSES:-3} --allow outlier,undercounted --multi "$T/multi_hits.csv"
