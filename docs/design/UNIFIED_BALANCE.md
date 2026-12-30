# Unified balance: three-layer damage and one price formula

Status: on through one line of `mods/cameo/mod.yaml`. Not played by people yet. Follows `REBALANCE_3LAYER_HANDOFF_20261222_07`.
It sets new prices before the weapon restructure that `BALANCE_PROGRAM_PLAN.md` section 0a puts first; the maintainer decides which order holds.

## The switch

One line in `mods/cameo/mod.yaml`, directly behind the `Rules:` block:

    Include: unified_balance_switch.yaml

The files marked "Generated" below come from the scripts in `tools/balance/unified`; its README says how to run them.

With the line: new prices, health, shields and damage tables. Without it: today's prices, health and damage. That file lists
`cameo|rules/unified_balance.yaml`, and it has to load after every content pack and after the `Rules:` block. The engine reads
`mod.yaml` from top to bottom, so a pack that is included further down needs this line moved behind it. The code asks for the world trait `UnifiedBalanceTables`, which only those rules add; without
the trait every warhead does what it did before. The bots' census follows the line too: `target_model.yaml` is generated without
the balance, `target_model_unified_balance.yaml` with it, and the world trait names the second. Without the trait the bots read the first.

## Files

| File | What it has |
|---|---|
| `mods/cameo/unified_balance_switch.yaml` | what the switch line includes: the list of the rules file below |
| `mods/cameo/rules/unified_balance.yaml` | the world trait, price tags, health and shield values, repair and self-heal steps. Generated |
| `mods/cameo/rules/unified_balance.tsv` | the damage tables and every unit's and weapon's place in them. Generated |
| `OpenRA.Mods.Cameo/Warheads/UnifiedBalance.cs` | reads the table, works out one hit |
| `OpenRA.Mods.Cameo/Traits/World/UnifiedBalanceTables.cs` | the world trait: names the table, keeps what is left of an impact's fixed reduction |
| `OpenRA.Mods.Cameo/Warheads/SpreadDamageWarhead.cs`, `TargetDamageWarhead.cs`, `HealthPercentageDamageWarhead.cs` | derive from the engine's types of the same name, so the rules need no change |
| `AreaDamageWarhead.cs`, `AreaDamagePercentageWarhead.cs`, `AffectsIntegrityWarhead.cs` (same folder) | the mod's own warheads, now asking the tables too |
| `OpenRA.Mods.Cameo.Unified/Warheads/BackFireShrapnelWarhead.cs` | a crash fix found in the duels, on with or without the switch |
| `OpenRA.Mods.Cameo.Test/UnifiedBalanceTest.cs` | the arithmetic, and that nothing changes without the trait |

Rows of the table file, separated by tabs:

| Row | Columns |
|---|---|
| `U` | actor, weight, unit type (one or two), class group, armor number, attacker class, damage factor in millionths |
| `W` | weapon, attacker class, factor in millionths, damage type, delivery, attacker class for the table |
| `T` | layer (0 weight, 1 unit type, 2 class), row and column, percent |
| `P` | armor types that stay as platings on top |

## One hit

The tables cover a hit when the target and the shooter each have a `U` row and the weapon has a `W` row for the shooter's
attacker class. Any other hit is worked out as before, with the warhead's `Versus` rows.

A covered hit:

1. The warhead's damage (with firepower, falloff and any plating) x the weapon's factor x the shooter's factor x the layer
   percentage. A percentage warhead starts from its share of the target's health. The layer percentage is the cube root of
   three table values (damage type against weight, delivery against unit type, attacker class against class group), rounded to a whole percent; a target with two unit types counts their geometric mean.
2. Divided by (100 + armor number) / 100.
3. Minus 10 x the armor number (10 for a Scout, so 100; 50 for a Superheavy, so 500), once per impact on one target however many warheads of the weapon land in that tick. A second
   shot pays it again, also when it hits the same spot in the same tick. A
   warhead with a delay lands later and pays it again. A warhead that spreads its damage over several ticks (`Ticks`) is one
   impact: a target pays on the first ring that reaches it. Fire and chemical damage skip this step.
4. At least 10% of step 1 gets through, and never less than 1.

All of it is in whole numbers. The old armor rows are not read for a covered hit, with three exceptions:

- While a shield is up, the hit takes the warhead's `Shield` row and the two factors: no layers, no armor number.
- A `Versus` row of 0 for an armor the target wears stays immunity: no damage, and it is not chosen as a target.
- A plating (`P` rows) keeps its `Versus` row when that is below 100. With several, the lowest counts.

Integrity damage (`AffectsIntegrity`, EMP) reads only those two exceptions for a covered hit: no factors, layers or armor number.

## Prices

    price = c x offence^0.51 x staying power^0.46 x range^0.04 x speed^-0.06 x (share of an army it can hurt)^0.50

The same for every faction. A price moves at most 1.5 times, or to the edge of its class band; the rest goes into health and damage.
Buildings are priced by what they produce or earn. A carrier sold with its passengers costs what the passengers cost.
Repair and self-heal steps follow the new health (F1, F2 and F4 of `tools/audit/audit_stat_formulas.py`); the power use of defenses (F7) was left alone.

## When something changes

- New unit or weapon: it works without a row, on today's table. Give it a `U` and `W` row to bring it in.
- Weapon split or merged: its `W` row belongs to the old weapon and has to be made again.
- A weapon's raw damage changed: its `W` factor has to change the other way, or the hit is stronger or weaker than calculated.
- A unit or weapon renamed: rename its rows in both files, or it falls back to today's table.
- New numbers: run `python tools/balance/extract_stats.py` afterwards, because both census files and the ledgers follow health and price.

## Known limits

Range and speed hardly count in the price. Upgrade prices are unchanged. Units choose targets by the tables, with the shooter's
own factor left out. The bots and the tooltips still read the old armor rows, and tooltips show the old armor names;
`UnifiedBalance.TryWorth` says what a weapon does to a type of unit, for code that wants to ask. Warp and passenger damage skip the tables. Generals has no
rows here.

`Trace: true` on the world trait writes every different hit, with its percentage and result, to `unifiedbalance.log`.
