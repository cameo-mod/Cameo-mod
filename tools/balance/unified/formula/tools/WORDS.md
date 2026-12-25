# How units got a weight, a unit type and a class (written December 21st, 2026, before the rules were applied)

The codes in `words_additions.csv` and `words_changes.csv` (W, G, F, V, E) are the rules below. They cover the 53 units without a word and the ones flagged for review.

Data: `inputs/inventory_upstream_only` (resolved rules). No side or faction outcome was looked at.
Seen before writing: the health of the example heroes and the health, range and speed spread of units that already have words.

## W. Weight of a hero (armor "Heroic")
Body health only. Shields are left out: a shield up uses its own values (design version 07, 3.5).
The maintainer's examples (section 8) give anchors: Tanya 44,000 = Scout, GDI Commando 80,000 = Light, Raynor 200,000 = Heavy, Volkov 400,000 = Superheavy.
Medium anchor = geometric mean of Light and Heavy (126,491). The cut between two neighbours is their geometric mean:
Scout below 59,330; Light below 100,595; Medium below 159,054; Heavy below 282,843; Superheavy from there up.
A named example keeps the weight the maintainer gave it even where the health rule says otherwise. Volkov's unit type is Infantry + Vehicle (the maintainer's "Cyborg Hero").

Not used: comparing with the infantry medians (Light 20,000, Medium 27,000, Heavy 44,500). It gives Tanya, both commandos and Volkov "Heavy", so 1 of 5 examples matches (Raynor).

## G. Class group (first line that fits), armed units without one
1. Carries units and is armed: Light combat vehicle (design 3.1 order).
Vehicles:
2. Build limit 1 and health at least 250,000 (10th percentile of Capital vehicles): Capital.
3. Main weapon range above 7,361 (90th percentile of Tanks) and health at most 120,000 (90th percentile of Artillery): Artillery.
4. Speed at least 100 and health at most 60,000 (10th and 90th percentiles of Light combat vehicles): Light combat vehicle.
5. Damage a second against aircraft more than 1.25 x the best against ground armor: Anti-air.
6. Otherwise: Tank.
Infantry:
7. Damage against vehicle armor / damage against infantry armor at least 1.32 (median of Rocket infantry): Rocket infantry.
8. Cost at least 300 and health at least 31,700 (geometric means of the Line and Heavy infantry medians): Heavy infantry.
9. Otherwise: Line infantry.

## N. Items with no armor, 1 health and no weapon
Weight Scout (lowest), marked guess. Economy and support is exactly 100 whatever the weight.

## Result against the maintainer's examples

| Example | Unit | Health | Health rule | The maintainer's word | Result |
|---|---|---|---|---|---|
| Asian Alliance commando | `asianalliance_commando` | 50,000 | Scout | Medium | no match |
| Tanya | `ra1_allies_tanya` | 44,000 | Scout | Scout | match |
| Volkov | `ra1_soviets_volkov` | 400,000 | Superheavy | Superheavy | match |
| Commando | `td_gdi_commando` | 80,000 | Light | Light | match |
| Raynor | `terran_jimraynor` | 200,000 | Heavy | Heavy | match |

Tanya, Commando, Raynor and Volkov are the anchors, so their match is by construction and proves nothing. The Asian Alliance commando is the only independent test and it misses: 50,000 health, less than the Commando, which is Light at 80,000, so no rule that rises with health can give both.

---

# Review of flagged rows (written before applying)
A row changes only when one of these fits. Everything else is left as it is.
- F1. A flagged fighter that also has a ground-only bomb is Strike aircraft (design 3.1: check by job, "the Yak also carries bombs").
- F2. A flagged fighter whose damage a second against aircraft is under half its damage against ground armor (mean of infantry and vehicle) is Strike aircraft. Half is a chosen cut; fighters run 0.70 to 1.02 and Harbinger 0.40.
- V1. Flagged infantry that moves on foot is plain Infantry and keeps its weight. Every such unit is a human or orc; vehicle armor there is toughness, not a machine body.
- V2. A gun carriage or wheeled robot vehicle with no body (Anti Tank Cannon, Plymouth Scorpion and Spider) is Vehicle.
- V3. An armed unit that does not harvest cannot be "Economy and support" (that group is never tuned). Class group by rules G5 and G7.
- Flying infantry: group changes only if G5 or G7 gives another group. G8 is not used: flight raises cost.

---

# Armed units drafted "Economy and support" (written 2026-12-21, before strength was looked up)
Design version 07, section 3.1: the group is for harvesters, MCVs, engineers, medics, repairers and unarmed transports.
- E1. Engineers, medics, repairers, miners and MCVs stay, whatever their gun.
- E2. Armed and carries units: Light combat vehicle (no cut-off).
- E3. Anything else would join: infantry, the group of its upstream unit type (Sniper, Rocket, Line); vehicles, the first of G2 to G6 that fits.
  It joins only if its strength per credit (`strength.csv`, no upgrades) is at least **0.5 x** the median of that group with the same unit type. Below that the gun is self-defence and it stays.
