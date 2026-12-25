# The scripts behind the unified balance

They made `mods/cameo/rules/unified_balance.yaml`, `mods/cameo/rules/unified_balance.tsv` and `mods/cameo/ContentPacks/Generals/yaml/unified_balance.yaml`. The scripts are as they were used, with paths, names and comments made neutral. They are not cleaned up, and nothing in the game or in CI calls them. `docs/design/UNIFIED_BALANCE.md` explains the damage rule and the switch.

## One command

    python tools/balance/unified/build.py --repo . --out /path/to/an/empty/folder

Out come the three files, in `final` below that folder, and a comparison with master at 5a585fffe: identical, byte for byte. It exits 1 on any difference. It took 16 and 18 minutes on a busy PC.

It needs Python 3.12 with numpy and scipy, git, and a clone with its full history (no shallow clone). It was run on Windows only.

`mods/cameo/ai/derived/target_model_unified_balance.yaml` and the ledgers are not made here: `python tools/balance/extract_stats.py` writes them from the rules (`tools/balance/census_document.py`).

## The inputs and where they come from

4.4 MB in 164 files, of which 3.4 MB are inputs. The biggest are the two unit lists.

| Input | Size | From | Can it be made again from the repository? |
|---|---|---|---|
| `inputs/inventory_upstream_only` | 1.2 MB | every unit, building, upgrade and weapon of the 33 factions in the rules of e87c9d17, and their three words | nearly. `units.csv` and `buildings.csv` come out the same. In `three_words.csv` some reasons are worded differently, `weapon_profile.csv` lacks 9 Warcraft 2 weapons, `sides.csv` lacks columns that are not used here. They are stored so that the one command starts from exactly what the files were made from |
| `inputs/inventory` | 1.5 MB | the same list with the Generals pack of December 21st in it | no: that merge was never a commit here |
| `inputs/tables.json` | 0.3 MB | the three damage tables and a factor for every weapon (step 1) | close, not identical (see below) |
| `inputs/results`, `inputs/numbers` | 0.5 MB | new prices, health and damage factors (steps 1 to 3), and the same joined for step 5 | close, not identical (see below); `numbers` comes from `results` by `formula/join.py`, identical |
| `generals/data` | 0.05 MB | the formula's own run on Generals, and 23 weapon rows | no: `generals/as_used` has the scripts, they do not run from this folder alone |

## The steps, from the rules to the files

| Step | Folder | Reads | Gives | Run again for this pull request? |
|---|---|---|---|---|
| 1. The formula: a weight, unit type and class for every unit, the three damage tables, fights, fair prices, new numbers for ground units | `formula/tools` | a checkout | `tables.json`, `three_words.csv`, `new_numbers_complete.csv` | yes, from an empty folder on e87c9d17: close, not identical (see below) |
| 2. Defenses, aircraft and ships | `formula/other_groups` | step 1 | `new_defenses.csv`, `new_aircraft.csv`, `new_ships.csv` | yes, after a fresh step 1: the same 197 units change; new prices differ on 5 aircraft (at most 0.7%), new health on 3 (at most 1.2%) |
| 3. Producers, refineries, harvesters, power | `formula/buildings` | a checkout, `formula/buildings/data`, `inputs/inventory`, `order_prices.csv` | `building_prices.csv` | yes, identical |
| 4. One set of number files | `formula/join.py` | `inputs/results` | `inputs/numbers` | yes, identical |
| 5. The two files for every faction but Generals | `tables` | `inputs` and this repository's history | checkpoints a365a22fc, 1151cf282, 3122f6b98 | yes, identical at every checkpoint |
| 6. The Generals rows and rules file | `generals` | `inputs` and this repository's history | checkpoints 90d660ff8, 607eb5546, 3e59cc545, 938eb078e | yes, identical at every checkpoint; some inputs are stored as data |

Steps 1 to 4 were made on master e87c9d17, step 5 follows master to 9cba6a67 and d1a0b0dc, step 6 needs the Generals pack at 30585f88. The three files in 5a585fff are those of 938eb078e, unchanged.

Steps 5 and 6 are explained in `tables/STEPS.md` and `generals/STEPS.md`.

## What is calculated, and what was set by hand

Calculated from the rules: the inventory, hits, fights, prices, health and damage factors. No value was measured in a running game.

Fitted to today's game: the three damage tables. They were then pushed by 21 targets.

Set by hand, and the first thing to look at for a new version:

| File | What was decided by a person or by a written rule instead of a measurement |
|---|---|
| `formula/tools/role_targets.json` | the 21 targets, each with its source: 12 published by the maintainer, 9 a reading of the maintainer's words |
| `formula/tools/words_additions.csv`, `words_changes.csv` | weight, unit type and class of units that `three_words.py` could not place, each with the reason and how sure it is; the codes are explained in `WORDS.md` beside them |
| `formula/tools/multi_hits.csv` | units whose shots hit more often than the fights count, each hit counted by hand; many are marked "guess" |
| `formula/tools/bands.py` | the price bands and steps, from `docs/balance/class_anchors.json` and the maintainer's price rules |
| `formula/tools/carriers.txt` | not a decision, but read out once: the 81 units that carry passengers from the start |
| `formula/other_groups/charge_rows.json` | not a decision, but read out once: the timing fields of 14 units that charge before they fire |
| `formula/buildings/data/building_prices_first_pass.csv` | two producers without an armed unit were added by hand |
| in the scripts | armor number 10 for each step, at least 10% of a hit gets through, a price moves at most 1.5 times, 50,000 credits a side, how tightly units stand (`--density 1.0`, a guess) |

What steps 5 and 6 changed by hand is in their `STEPS.md`.

## New numbers onto a newer master (version 3)

1. New numbers from the rules. `TREE` is the checkout whose rules are read, `S` the scripts in this one; they need not be the same (e87c9d17, the master of the stored numbers, does not have the scripts). Step 2 also needs `rustc`.

        export TREE=/path/to/the/checkout/to/price
        S=$PWD/tools/balance/unified/formula
        mkdir run && cd run
        bash $S/tools/run_formula.sh
        bash $S/tools/complete_set.sh
        bash $S/other_groups/run_groups.sh
        bash $S/buildings/run_buildings.sh
        bash $S/collect.sh new_inputs

   Everything lands in the new folder `run`; `new_inputs` is laid out like `inputs`. `run_formula.sh` took 27 minutes, `complete_set.sh` 8 and `run_groups.sh` 8. (`settle_numbers.sh` gives a second, more careful set that was not used.)

2. The two files from those numbers, on the rules of any commit:

        python tools/balance/unified/tables/fresh.py --repo . --commit COMMIT --inputs run/new_inputs --out /path/to/an/empty/folder

   It reads the rules with the balance switched off and runs steps 1 to 6 of `tables/STEPS.md`. At the end it lists what it had to skip. Tested twice, 13 and 17 minutes: on the rules our first set was made for, both files come out as committed then (a365a22fc); on 5a585fffee75 it runs to the end with the stored numbers.

   What it does not do: Generals rows (they are made in `generals`, for fixed commits only), and the correction of upgraded weapons (steps 8 and 9). Without that correction, upgraded or elite weapons that are missing in `weapon_profile.csv` count as cannons, whatever they are; look at those rows by hand. With old numbers on newer rules, a renamed unit gets no price and a weapon whose damage changed keeps its old factor, so run step 1 first.

| For version 3 | Files |
|---|---|
| To change first | `formula/tools/role_targets.json` (what each class should do to each other), `formula/tools/three_words.py` with `words_additions.csv` and `words_changes.csv` (which unit is in which class), `formula/tools/fit_tables.py` and `layer_shares.py` (the names of the weights, types and classes: 18 classes now) |
| To change if the damage formula of a hit changes | `formula/tools/side_strength.py` and `fight_sim.py`, and their copies in `formula/other_groups`: they have to calculate what `UnifiedBalance.cs` does |
| To change if other class names come in | every rule that names a class: search for "Line infantry" in `formula/tools`, `tables` and `generals` |
| To make again on another master | `formula/buildings/data`: costs, production and income of December 21st, 2026 (`production.py`, `economy.py`). `run_buildings.sh` reads from `TREE` only what a building does |
| Leave as they are | `build.py`, `tables/build.py`, `generals/build.py` and `inputs`: they are the proof of the present files and rebuild fixed commits. `formula/tools/engine_rules.py`: reads the rules as the engine merges them |

Units of the Generals pack have no draft class here: `three_words.py` reads one from `generals_classes.csv` if that file is in the inventory. For the present files their words came from `generals/data/words.csv`.

### Why step 1 is close and not identical

The fresh run changes the same 477 ground units. New prices differ on 8 of them (at most 1.9%), new health on 33 (at most 5.9%), damage factors on 256 (at most 2.3%). The reason: three demolition vehicles were moved from "Economy and support" to "Melee" after the damage tables had been frozen. A fresh fit knows that, so some table values come out one point different and everything after them moves a little. The stored results in `inputs/results` are the ones in the game's files.

## What it cannot see

No matches were played on these numbers. In the calculated fights the armies meet and stand: range and speed hardly count, and slowing, EMP, stealth, mind control, healing and player skill are not in it. Ground units outside the fit came within 15% of their fair price in 78% of cases at the finest time step; the goal was 80%.
