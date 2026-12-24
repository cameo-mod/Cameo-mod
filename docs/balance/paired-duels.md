# Paired balance trials

Use the static scorecard to identify an extreme and the resolved game rules to check why it appears. A boot, a static pass, a controlled unit fight, a bot series and a human game answer different questions. Keep their results separate.

## Starting a trial

Start with a claim that could be disproved. For example, moving the first tech building ahead of duplicate production should make an anti-armour unit available earlier without delaying the first factory. Record the original cost, health, cadence, role and prerequisites, the hypothesized mechanism and the expected counter. Check the loaded manifest, actual armament, inherited warheads, armour and conditions such as cover. Check that the bot deploys its starting unit, spends, recognizes its base, gathers resources and can train the intended unit.

Freeze a control before the experiment. Use separate output folders and the same map file, seeds, starting cash, bot, speed and time limit for each version. Change one mechanism at a time where possible. Keep a combined experiment separate so that the interaction can be measured. The handoff suggests a 25% adjustment per number in one round, and touching no more than roughly one fifth of a roster. These are trial defaults, subject to review.

## Reproduction on Windows

Use a fresh DEV build from the current checkout with the headless platform. The local hovering-MCV engine patch must be present to test Scrin. Use the normal build preflight, then verify the DEV launcher. A dry run writes the two oriented maps into a new directory without starting a match.

~~~powershell
.\launch-dev.cmd -CheckOnly
$root = Join-Path $HOME 'Documents\cameo-balance'
python -X utf8 -B tools/balance/run_paired_duels.py --factions scrin td_gdi --seed 12301 --out "$root\map-check" --dry-run
~~~

Run this block once for the control and once for a separately prepared candidate. Set the label accordingly. Use fresh seeds for a new validation study. This example reproduces the original test schedule with two starts on every seed.

~~~powershell
$label = 'control'
foreach ($seed in 12301..12315) {
    $map = if ($seed % 2) { '_ra_a-nuclear-winter.oramap' } else { '_ra_green-belt.oramap' }
    python -X utf8 -B tools/balance/run_paired_duels.py --factions scrin td_gdi --seed $seed --map "mods/cameo/maps/$map" --out "$root\$label-$seed"
    if ($LASTEXITCODE) { throw "Check $label seed $seed" }
}
~~~

The runner pins the seed, launches two headless games and gives each a private support directory. The maximum-speed timer caps a game at 60,000 ticks. Keep the output tree in place because results reference the original server log paths. The runner records the Cameo revision, YAML and DLL fingerprints. Record the engine pin, any local patches and the exact source tree separately. The checker also accepts original handoff output without DLL hashes. In that case verify the binaries independently.

~~~powershell
$a = 12301..12315 | ForEach-Object { "$root\control-$_" }
$b = 12301..12315 | ForEach-Object { "$root\candidate-$_" }
python -X utf8 -B tools/balance/paired_duels.py @a
python -X utf8 -B tools/balance/paired_duels.py @b
python -X utf8 -B tools/balance/duel_report.py --control @a --candidate @b --out "$root\comparison.html"
~~~

## Interpreting the results

- Exit 2 from the checker means invalid evidence. Inspect the mismatched record, map, build, seed, seat, handicap or inactive player. Never silently discard a crash or replace an unfavourable result.
- Exit 1 means insufficient evidence or a result outside the proposed band. Two recorded losses count as unresolved. Exit 0 means an observed win share between 40% and 60% inclusive in at least 30 completed games with swapped starts. This provisional screen does not establish statistical equivalence. Report the actual counts, map split, side split and unresolved games.
- Compare the same game tick while both versions are still playing. Use earnings, spending, army value and kills separately. A longer game usually generates more spending and more kills. Compare differences within each seed and home cell, then average the two starts before counting how often a change helped. Fifteen seed pairs are fifteen comparisons.
- Victim credit measures finishing blows. Starting and free actors count as created. Check composition, support, upgrades, splash and the cost of losses before concluding a unit is efficient. Report any strength gained outside the intended role.
- Retest against another opponent and hold out a map or fresh seeds. The final check is a human skirmish against the original complaint, including whether the counter remains readable and available in time.
