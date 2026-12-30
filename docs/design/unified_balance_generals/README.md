# How a Generals price and health are worked out

`generals_prices.tsv` has one row per priced Generals actor. `python check_prices.py` recomputes the formula price of every
ground unit from its inputs (only the two files beside it and `price_constants.json` are needed).

## Ground units

    price = exp(p0) x (offence/mid)^0.51 x (staying/mid)^0.46 x (range/5)^0.04 x (speed/mid)^-0.06 x share^0.50

The constants are in `price_constants.json`; they were fitted once on the other factions' units and not changed for Generals.
The inputs come from a computed battle, not from the rules alone:

- the armies are the other factions' ground units, each class given the same money, at today's numbers;
- offence: how much of that army's value one unit removes a second;
- staying: how many seconds one unit lasts in it;
- range in cells, speed in cells a second;
- share: how much of that army the unit can hurt at all.

That battle is the fight model in `tools/balance/unified/formula/tools` (every unit and weapon read from the rules). Its run
on Generals takes long, so its results are given in the table.

## From formula price to the numbers in 802

1. The price moves toward the formula price by at most 1.5 times from today's, stays inside 75 to 350% of the class cost where
   the class has one, and is rounded to 10.
2. What the price does not cover goes into health (steps of 1,000) and damage by one factor:
   k = (new price / formula price)^(1 / (0.508 + 0.463)); health x k, the unit's damage factor k.
   Then one settling round: the formula prices the unit again with its new numbers, and health and damage take what is
   still off (so the factor in the table can differ a little from k).
3. If health and damage would more than double or halve, the unit keeps today's numbers (marked in the reason column).
4. Heroes and support units keep today's numbers; a carrier sold with passengers costs what they cost.
5. Repair and self-heal steps follow the new health.

Defenses and aircraft are priced the same way by their own group formulas (fitted to defenses and aircraft); buildings by
what they produce or earn. Copies (bot versions, the Boss General's copies) take their original's price, health and repair
steps.

## The other two tables

- `copies.csv`: every copy of a Generals unit (bot versions, copies for powers, the Boss General), its original, and whether it takes the original's numbers or differs on purpose.
- `left_out.csv`: armed Generals actors without a row in the damage tables, each with the reason.
