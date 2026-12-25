# From the formula's result files to the two table files

This folder rebuilds `mods/cameo/rules/unified_balance.yaml` and the rows of `mods/cameo/rules/unified_balance.tsv`
that do not belong to Generals (those are made in `../generals`).

```
py build.py --repo CHECKOUT --out EMPTY_FOLDER
```

Needs Python 3.12 or newer with numpy and scipy, git, and a clone with its history. It takes the rules each step was
made against from that history, runs the steps in order and compares the result with three commits:

| commit | what it is |
|---|---|
| `a365a22fc` | the first set, December 23rd |
| `1151cf282` | the same after master `9cba6a67` |
| `3122f6b98` | upgraded and elite weapons corrected, December 24th; the table on the merged master has the same rows plus the Generals rows |

All three rebuild line for line.

## Inputs (`../inputs`)

| file | what it holds | where its numbers come from |
|---|---|---|
| `numbers/ground_units_complete.csv`, `defenses.csv`, `aircraft.csv`, `ships.csv`, `buildings.csv` | the formula's results: new price, health and damage factor of every unit and building (`../formula/join.py` makes them from `results/`) | calculated (`../formula`); what the formula leaves alone keeps today's values |
| `numbers/unit_words.csv` | weight, unit type and class group of every unit | given by written rules, some after a review by hand |
| `tables.json` | the three damage tables and a factor per weapon | calculated by a fit to today's game; the role targets that push it are SET BY HAND from the design |
| `inventory_upstream_only/*.csv`, `inventory/*.csv` | every unit, building, upgrade and weapon as the rules had them on December 21st, without and with Generals | copied from today's game by the inventory scripts in `../formula/tools` (`build_inventory.py`, `unit_profile.py`, `three_words.py`, `side_strength.py`) |

## Steps

| step | script | reads | writes | where its numbers come from |
|---|---|---|---|---|
| 1 | `overlay_make.py` | `numbers/`, `tables.json`, `three_words.csv`, master `e87c9d17` | price, health and shields (yaml), first layer table | calculated; shields are scaled like health; actors that only inherit a change get today's value back; weight points 10 to 50 SET BY HAND (design) |
| 2 | `census.py` (with `fit_tables.py`, `side_strength.py`) | the table of step 1, `tables.json`, inventory, `e87c9d17` | rows for everything that fights (tsv) | weapon factors calculated; actors without words get them by two rules SET BY HAND: another form of a unit keeps its words and factor; a drone, missile or strike plane is Scout, Aircraft or Vehicle, with its maker's class and factor |
| 3 | `fix_states.py` (with `fit_head.py`) | the table of step 2, `tables.json`, inventory, `e87c9d17` | the table again, `states.csv`, `state_rows.csv` | calculated; SET BY HAND: a warhead counts as a main one from half the largest, a state is fitted again when it is more than 2% off today's advantage |
| 4 | `cargo_rule.py` | the trees with and without the balance | prices of carriers sold with their passengers | calculated from the passengers' new prices (the maintainer's rule) |
| 5 | `assemble.py` | the files of the steps before | the two files in a tree | the header comment and the World entry are written text |
| 6 | `heal.py` | the trees with and without the balance | repair, self-heal and upgrade shield regeneration | calculated with the repository's rounding (`audit_stat_formulas.py` F1, F2, F4) |
| 7 | `follow_master.py` | the files of `a365a22fc` in the merge with master `9cba6a67` | both files | the V1 truck's new name; raw damage of the Conscript's rifle, the Dragunov and the Hydralisk's spit before and after that master TYPED BY HAND from the two rules; the factors are calculated over every unit's health |
| 8 | `fixrows85.py` (with `check85.py`, `deep85.py`, `states85.py`, `final85.py`, `misclass85.py`) | `607eb5546`, the changed files as at `8aa1d670`, `inventory/` | `rows85_fix.tsv` and `.csv` (a reason per row) | calculated fits; SET BY HAND: which rows: the rule "filed as a cannon while the starting weapon is not" (`china_dragonfirestorm2` left out by name), plus `usa_gunshiparty` and `usa_gecarpetnuke` (rebuilt by pull request 800) and the Cyclone's missing lock-on row |
| 8b | `conscript_factor.py` | as step 8 | the Conscript's factor | calculated by bisection: the factor at which a volley on infantry is what it was before the master change |
| 9 | `apply85.py` | `rows85_fix.tsv` | the table | the Conscript's factor 82970 is TYPED into the script (step 8b calculates it and `build.py` compares); taking it in place of step 7's 87632 was a decision, so that infantry takes the same volley as before on average |

No number in the two files was read from a fight in the engine. Engine fights were used to choose between the two sets
of numbers the formula made, and the complete set is the one here.

## New results on a newer master

`build.py` rebuilds the three commits above. To put other formula results on any commit:

```
py fresh.py --repo CHECKOUT --commit COMMIT --inputs FOLDER --out EMPTY_FOLDER
```

`FOLDER` is laid out like `../inputs`: `numbers/`, `tables.json` and `inventory_upstream_only/` (the inventory of the
formula run). It runs steps 1 to 6 on the rules of `COMMIT`, read with the balance switched off, and writes
`unified_balance.yaml` and `unified_balance.tsv` (without the Generals rows, see `../generals`). At the end it prints
what it had to skip, with the full lists in `skipped.json`: buildable units without words in the inputs that took another
actor's row by the rules of step 2 (read these first: a renamed or new unit can get one), units in the inputs that the
rules no longer have, weapons in `tables.json` that are gone, actors with a damaging weapon and no row, and weapon and
class pairs without a row.

Two things it does not do:

- A weapon whose damage changed after the inputs were made keeps its old factor. A new formula run on the newer rules
  gives new inputs and new factors.
- Steps 8 and 9 (upgraded weapons filed as cannons) are tied to the trees of December 24th and do not run, so a new set
  has those rows filed as cannons until the same rule is applied to it.

## Rows and units that no script made

None: the three commits rebuild from the steps above. The values typed by hand are the ones named in the table.

## What differs from the scripts as they ran

- Paths: every script takes them from `where.py`; `build.py` takes the rules from the history.
- Reports that compared with test tables, fight logs or other sheets are left out; they wrote no table.
- `overlay_make.py` walked an unordered set when writing inherited values back, so the order of a few lines inside
  one actor changed from run to run. It now walks it in the order the committed file has.
- Of `fit_tables.py` and of the step 8 scripts only the parts the steps run are here.
