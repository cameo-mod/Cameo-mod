# The Generals rows and the Generals price file

```
py build.py --repo CHECKOUT --out EMPTY_FOLDER
```

`CHECKOUT` is a clone of the repository with its history. Python 3.11 or newer with `numpy` and `scipy`, and `git`. No game and no built engine
are needed. The driver unpacks the rules of the commits it needs into `EMPTY_FOLDER/trees`, builds the two files for each checkpoint from their state
before it, and compares them with the checkpoint. It takes several minutes; the log of each step is in `EMPTY_FOLDER/logs`.

The Generals rows are the rows of `rules/unified_balance.tsv` that the second pull request added to the first one's table. Where a checkpoint also
changed rows of the first pull request (a merge), only the Generals rows are compared; those other rows are made in `../tables`.

| Step | Script | Reads | Writes | Where the numbers come from |
|---|---|---|---|---|
| 1a, checkpoint 90d660ff8 | `step1_rows.py` | rules at 3743ee6cd; the first pull request's table at a53ac77c1; `data/generals_complete.tsv`, `data/no_words.csv`, `data/words.csv`; `../inputs/tables.json`, `../inputs/inventory*` | 263 unit rows and 465 weapon rows | Calculated: weapon factors fitted against today's damage. Unit rows of copies, forms and wrecks are copied from their source. SET BY HAND: the seven weapons pull request 800 had redefined, which are fitted again (`CHANGED_` in the script) |
| 1b, checkpoint 90d660ff8 | `step1_yaml.py` | `data/generals_complete.yaml`; rules at 3743ee6cd and a53ac77c1 | the price file | Calculated: the formula's prices and health; the repair and heal steps follow the new health. Copied from today's game: the entries that keep today's value on an actor that copies a changed one |
| 2, checkpoint 607eb5546 | `step2_census.py`, `step2_rows.py`, `step2_apply.py` | rules at 8aa1d6704; `../inputs/inventory`; step 1's `added_rows.csv`; the two files at 906885f17 | rows for actors that had none, copies' price, health and repair steps | Calculated factors; copies take their original's values. SET BY HAND: the eleven actors and which unit each of them copies, and the reasons for leaving actors out (both written in `step2_rows.py`) |
| 2d, checkpoint 607eb5546 | `step2_clustermine.py` | the table after 2c | the unit row and the weapon row of the cluster mine pull request 800 added after step 2's rules | SET BY HAND: a copy of the China minefield's two rows |
| 3, checkpoint 8d9d90a3d (a merge) | `apply_rows.py data/rows_merge.txt` | table at 607eb5546 | 15 weapon rows | Calculated by the check of upgraded weapons (weaker than the weapon they replace, or filed as another kind). `../tables` runs that check (`fixrows85.py`, step 8 there); the values are recorded here, old and new, so that this folder stands on its own |
| 4, checkpoint 7cdb11af0 | `apply_rows.py data/rows_upgrades.txt` | table at 7ae017002 | 3 weapon rows | Calculated by a second round of that check (`as_used/state_checks/fit87.py`, `items87.py`); recorded as data, because those scripts do not run from this repository |
| 5a, checkpoint 3e59cc545 | `apply_rows.py data/rows_garrison.txt` | table at f90e60528 | 5 weapon rows: guns fired from inside | Calculated by `as_used/state_checks/rows_garrison.py` so that a soldier inside hits as hard as outside; recorded as data, because it does not run from this repository |
| 5b, checkpoint 3e59cc545 | `step5_firebases.py` | the two files after 5a | the two Fire Base copies of the computer players | Copied from the Fire Base's own values |
| checkpoint 938eb078e | none | | | This commit changed no Generals row |

## Values that no script here makes

- `data/generals_complete.tsv`, `data/generals_complete.yaml`, `data/no_words.csv`, `data/words.csv`: the output of the formula's own run on the
  Generals (prices, health, three words for each unit, the first weapon factors). That run computes fights for hours and reads more than the
  repository holds, so its output is included. Its scripts are in `as_used/formula_run`.
- `data/rows_merge.txt`, `data/rows_upgrades.txt`, `data/rows_garrison.txt`: 23 weapon rows, listed above.
- `../inputs/inventory`: the inventory of every buildable thing and its three words.

No value was measured in the engine.
