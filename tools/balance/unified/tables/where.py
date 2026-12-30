"""Where the steps read and write. build.py sets UNIFIED_WORK to a folder below --out; nothing else is configurable.
The inputs stand in ../inputs, the rules taken from the repository's history in $UNIFIED_WORK/trees."""
import os, pathlib

HERE = pathlib.Path(__file__).resolve().parent
IN = HERE.parent / "inputs"
WORK = pathlib.Path(os.environ["UNIFIED_WORK"]).resolve()
TREES = WORK / "trees"
NUMBERS = WORK / "numbers"  # what the steps pass on: unified_balance.yaml and .tsv
