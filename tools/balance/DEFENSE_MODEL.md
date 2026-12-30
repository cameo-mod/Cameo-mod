# Static defense comparisons

Use `--defenses` on the four commands below. Omitting it runs the existing mobile path. These commands read live rules and report comparisons. They do not change costs, assignments or gameplay.

```sh
python tools/balance/class_membership.py --defenses
python tools/balance/check_band.py --defenses --actor-prefix td_gdi_advancedguardtower
python tools/balance/anchor_readiness.py --defenses --class defense.air
python tools/balance/assign_references.py --defenses --actor-prefix td_nod_samsite
```

Use `--json PATH` for a new JSON file outside the checkout. Each report includes a digest of normalized scenario inputs, resolved site records, selected filters and registry. `--faction` matches a ledger filename stem. Use `--actor-prefix` for shared sites and sites without ledgers. Filtered readiness reports still show coverage of each full role.

## Reading the reports

* Membership starts from `defense_roster.csv` and checks for additions using ledger subtypes, defense sections and live building queues and arms. Each actor appears once, including attachments. New or ambiguous sites stay pending. Keep the reviewed roster separate from the mobile ledger namespace.
* The roster distinguishes ordinary direct fire, separate mechanics, nonstandard access and exclusions. Only direct sites with known cost, HP, armor, tier and an eligible weapon enter the comparison. A role needs an approved reference. Vehicle and infantry screens are separate. The two air and two mixed references each evaluate against themselves. Other sites use the primary in `defense_anchors.json`, with alternatives shown alongside.
* The model uses powered, unranked base weapons and unconditional modifiers. For each single-armor target it evaluates one central hostile contact per shot. Percentage points per second add damage in proportion to target maximum HP. Each target gets its own usable range and three-input formula evaluation. The mean gives equal opportunity to each target in the profile. It does not assume simultaneous ground and air fire.
* The cost ratio uses reference purchase cost as denominator. `versus_current` uses the site's own purchase cost. Different body armor leaves a provisional scenario pending until a common incoming damage mix is available. Multi-arm overlaps, charge mechanics, passenger payloads and unsupported delivery keep separate reasons. Tesla timings are theoretical minimum cycles.
* Spare power is the default. For a sensitivity check add `--power-rates PATH` to the band or readiness command. Supply a JSON object keyed by ledger, for example `{"tiberiandawn_gdi": 4}` for the AGT self-check. Specify both sides' rates for each comparison. The reference drain is costed before scaling and the member's drain is subtracted once afterward. Missing rates leave the affected comparison incomplete.
* The reference command reviews existing saved matches against faction routing and available peer target data. A surviving match still needs a delivery and state check. No peer is promoted to an approved anchor.

The band command exits **2** for incomplete direct coverage or an empty check, **1** for complete coverage with a band flag and **0** for a complete check without flags. The full roster intentionally includes unresolved cases. Use the reasons in the report before interpreting the flags. Counts in membership, readiness and peer reports are informational.

## Maintaining the inputs

To review a new defense, record its role, route and base weapon names in the roster. Preserve repeated gun names if two slots use the same weapon. Check target masks, purchase gates and upgrade conditions in the active rules. Change approved reference data only after reviewing drift against live profiles. The registry lives outside `docs/balance` so it does not enter mobile JSON discovery. Changes to `class_membership.py` still affect workbook provenance.

This screen estimates nominal output. It cannot prove acquisition, aiming, uptime, splash victims, access in a particular game or a fair price. Use a separate controlled encounter if any of those could change the decision.
