# How the money comes in (Zero Hour)

`economy.csv` has the numbers with their source files. Beyond the INI files, three things were read in the released engine source and are needed to use them: a
supply hands over one box per load delay and the supply center takes the whole load in one action; `UpgradedSupplyBoost` is added once per trip, with Supply Lines
for the Chinook and with Worker Shoes for the Worker; a Hacker uses the faster interval while inside a building.

**Time for one trip (calculated, ignores speeding up, turning and docking moves):**
boxes x load delay + unload delay + 2 x distance / speed.

Worked example at a distance of 300 units (calculated):

| Carrier | Trip | Money | Per second |
|---|---|---|---|
| Chinook | 8 x 1.2 + 2.9 + 2 x 300/150 = 16.5 s | 600 (660 with Supply Lines) | 36 (40) |
| Supply Truck | 4 x 1.0 + 0.4 + 2 x 300/40 = 19.4 s | 300 | 15.5 |
| Worker | 0.15 + 0.15 + 2 x 300/25 = 24.3 s | 75 | 3.1 |
| Worker with shoes | 0.15 + 0.15 + 2 x 300/30 = 20.3 s | 83 | 4.1 |

Steady incomes (calculated): a regular Hacker 2.5 per second outside, 2.8 inside the Internet Center (3.1 for the Infantry General); a Black Market 10; an Oil
Derrick 16.7 (18.3 with Supply Lines); a Supply Drop Zone 1,500 every 120 s, 12.5 per second (1,650 and 13.8 with Supply Lines).
