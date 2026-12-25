# The scripts behind the recorded values, as used

These scripts made the values that `../build.py` reads as data. They are here as they were used, with paths, names and comments made neutral.
**They do not run from this repository:** they read folders and files that are not in it. The tools they import are in `../../formula/tools`,
`../../formula/buildings` and `../../formula/other_groups` (later copies of the same files).

## `formula_run/`: the formula's run on the Generals

Made `../data/generals_complete.tsv`, `generals_complete.yaml`, `words.csv` and `no_words.csv`.

| Script | What it does | Reads that is not in the repository |
|---|---|---|
| `mk_tree.py` | builds the test tree of the first run: the mod with the Generals pack at one commit | a copy of the mod with the pack |
| `generals_words.csv` | the three words of each Generals unit, with a reason and how sure; made by hand | |
| `gen_tables.py` | adds damage factors for the Generals weapons to the fitted tables | the frozen tables and fit tool, the run's inventory |
| `generals51.py`, `common.py` | the first outside test on the Generals: frozen tools and tables, fight grid, fair prices, formula prices, side test | frozen tools, inventory and price files of the formula's run |
| `mark.py` | the marks of the side test | the run's price sheets |
| `generals37.py`, `mk_tree37.py` | the same test on a newer head of the pack, and its tree | the first run's folder, a checkout of the pack |
| `rerun44.py` | runs all the steps below on a given head | the run's folders, a checkout of the pack |
| `generals44.py` | prices and health of ground units (careful and complete), defenses and aircraft; `words.csv` | the outside test's folder, the inventory, the group models |
| `buildings44.py` | prices of the Generals buildings | the inventory, the building price sheet |
| `weapons44.py`, `make.py` | the list of damage warheads that have to change | the number files of the run |
| `cells44.py` | weapon factors for every weapon and attacker class the list asks for | that list, the frozen fit tool, the inventory |
| `genversus44.py` | which weapons carry the Generals' extra armor row | a checkout of the pack |
| `head_check44.py` | actors without words: `no_words.csv` | a checkout of the pack, the run's words |
| `emit44.py` | writes `generals_complete.tsv` and `.yaml` (and the careful set) | the sheets above, the first pull request's table, the inventory |
| `loadtest44.py` | loads the price files after the Generals rules and compares | the run's tree |

The script that copied review sheets for a hand-over is left out; it made no value.

## `state_checks/`: upgrades and guns fired from inside

| Script | What it does | Reads that is not in the repository |
|---|---|---|
| `check_states.py` | compares every upgraded or elite state with its starting weapon | a checkout of the pack |
| `fit87.py`, `items87.py`, `apply87.py` | the second round of rows for states that came out weaker or filed as another kind (`data/rows_upgrades.txt`) | a checkout of the pack, the inventory |
| `garr_scan.py`, `garr_compare.py`, `rows_garrison.py` | a soldier's gun fired from inside against its own gun (`data/rows_garrison.txt`) | a checkout of the pack |

The first round of that check (`data/rows_merge.txt`) runs: it is in `../../tables` as `fixrows85.py` with its helpers.
