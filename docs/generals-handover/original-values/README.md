# Original values of the USA, China and GLA units and buildings (Zero Hour)

Three CSV files, read from the Zero Hour INI files. Numbers are exactly as in the files: build times in seconds, delays and reload times in milliseconds,
speeds, ranges, radii and sight in the game's own distance units.

- `units.csv`: 441 objects of the three sides and their generals (vehicles, soldiers and aircraft, buildings): price, build time, health, armor type, speed,
  sight, locomotor, prerequisites and the INI file each comes from. Some objects are helpers of a unit or a power (drones, support aircraft) with no price.
- `weapons.csv`: 660 rows, one per object, weapon set and slot: damage, type, radius, range, delay between shots, magazine and its reload, weapon bonuses.
- `upgrades.csv`: what each upgrade changes: every module of an object that names an upgrade with what it sets, weapon and armor sets an upgrade switches to,
  and the weapons' bonus lines.

Left out: the Boss general (not a side a player picks), ShockWave, objects that only change a picture (`ObjectReskin`, same values as their parent), and objects
that only the original Generals has. Cutscene and General's Challenge copies (`CINE_`, `GC_`) are left out too. Four objects have no English name in `generals.csf`. A unit the campaign or a power creates may appear beside the one you build.

Checked by hand against the INI files, price, build time, health, sight and the first weapon's damage, range, delay, magazine, reload and damage type, with no
difference: Crusader, Paladin, Humvee, Ranger, Red Guard, Battlemaster, Overlord, Rebel, Scorpion, Patriot Battery. The other rows were not checked one by one.
The upgrade file was not checked by hand.

A price is for one ORDER. A barracks line `QuantityModifier` can make more than one unit for it: the Red Guard comes two for 300 (China, the Nuke General
and the Tank General; `FactionBuilding.ini`, `NukeGeneral.ini`, `TankGeneral.ini`). The Infantry General's Mini-Gunner has the line with 1.

In `weapons.csv`, a row whose set condition is `PLAYER_UPGRADE` can name the same weapon as the plain row: the upgrade changes it through its weapon bonus line.

`economy.csv` with `economy.md`: supply trips, Hackers, Black Market, Supply Drop Zone, Oil Derrick and the upgrades that change them.
