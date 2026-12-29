# Cameo contributor checks

Start with `AGENTS.md` for ownership and permissions. Use `docs/TASK_INDEX.md` to find the relevant tools and sections, then follow the reading order in `docs/README.md`. Consult `docs/LESSONS_LEARNED.md`, `docs/AGENT_WORKSPACE.md`, `docs/DESIGN.md` and `docs/audit/SUMMARY.md` for the relevant checks. Check each handoff against the source revision and the current task before resuming work.

For weapon work, consult `docs/design/WEAPON_3WAY_SPLIT.md`, `docs/design/WEAPON_TYPE_SYSTEM.md`, `docs/design/BALANCE_PROGRAM_PLAN.md` §0a and `docs/design/SPREAD_FALLOFF_PLAN.md`.

`docs/AGENT_CONTRACT.md` is the authoritative full text of the technical rules summarized here. Keep the rule numbers stable. See `docs/WORKFLOW.md` for contributor roles and the Review and validation section below for the order of checks. Verify technical claims against the source and results from the revision you are reviewing. Flag conflicting instructions to the maintainer before acting.

## Rules

1. **Check the main menu before committing engine content.** After rebuilding, record the existing exception logs and run the authorized boot check. Confirm the menu visually and check for a fresh `MenuPostProcessEffect.PostWorldLoaded` entry in `perf.log`. Confirm that no new `exception-*.log` appeared. The repository hook checks the marker and log freshness. Record the menu and exception checks separately.
2. **Scoped `git add <files>` only** — never `-A` / `.` / `--all`; never `git stash` or `checkout -- .` (shared tree).
3. **Never hand-edit a balance number** — `extract_stats` → ledger → `apply_balance --confirm` (maintainer order).
4. **`Versus` lives only in `^Warhead_*` templates**; never change a warhead / `Burst` / `BurstDelays` without permission.
5. **Weapon 3-way split preserves resolved behaviour**; `find_empty_warhead.py` = 0; verify with `review_resolve_diff.py`.
6. **One owner per file-set** (`BALANCE_PROGRAM_PLAN.md` §2): check `git log -3 <file>` + mtime before editing.
7. **Rebuild C# before booting.** Use the platform build entry point in `README.md` for the revision being tested. Rebuild after switching branches. Treat `engine/` as a fetched dependency. Check for a mod-side solution first. Follow the separate engine review and pin procedure in `AGENTS.md` when engine source must change.
8. **Audit reports regenerate only via `bash tools/audit/run_all.sh`, only from a complete tree** (engine built, not shallow).
   8b. The engine **drops unknown yaml fields silently** — run `audit_dead_warhead_fields.py`; verify field names exist.
   8c. A "derive unless overridden" default is invisible when upstream always overrides — assert the DERIVED value.
   8d. Every warhead family is unique (`audit_family_uniqueness.py`); radius = (N-1) x Spread; `splice_templates.py --all`.
   8e. **Never hand-parse yaml** — `miniyaml.Ruleset.resolve*`, `weapon_efficiency.versus_of`; a result contradicting a law is a bug.
   8f. **Grep `docs/DESIGN.md` before designing anything** (§12.0h MEAN-100, §12.0c Shield, §12.0d class tilt are ruled).
   8g. **An override is a cancellation** — keep `-Key@X:` unless no ancestor defines it; `RESOLVE-VERIFIED`; `audit_shrapnel_chains.py`.
   8h. **A rename breaks maps** — `audit_map_actors.py` after every rename batch.
9. **Underscore-only naming** — no hyphens in ids, files, fluent keys.
10. **Attribute contributions accurately.** Use the contributor’s own approved attribution. Never copy a co-author trailer from another change.

## Review and validation

Follow `AGENTS.md` for ownership and task scope. Only the coordinator designated by `docs/WORKFLOW.md` may merge to master or run A/B comparisons. The exact revision requires independent review by a different model than the author. Then run the full local suite and have the maintainer playtest the revision. Only after those checks pass may the coordinator perform an authorized merge. This order takes precedence over `docs/WORKFLOW.md` §3 until that section is corrected. Keep new behaviours behind switches that preserve existing defaults. For an authorized A/B comparison, the coordinator uses `tools/ai/apply_increment_switches.py` with the approved revision and matched settings. Use mirror matches only until the approved rebalance, with the two factions run separately. Record the factions, seed, switches and results. A/B comparisons measure behaviour only. They do not determine merge eligibility.

Use the balance pipeline in rule 3. Read the current flat damage step from `DAMAGE_STEP` in `tools/balance/formula.py`. Percentage conversion uses `DAMAGE_PER_PERCENT` and `percentage_twin`. Never derive that conversion from the flat step or use `FirepowerMultiplier` to compensate for rounding.

Keep design decisions in `docs/DESIGN.md`, lessons in `docs/LESSONS_LEARNED.md` and reproducible numeric claims in `docs/audit/doc_claims.yaml`. See `docs/MIGRATION.md` for self-contained content packs and `docs/Cameo_Knowledge_Base_Manual.md` for engine and C# reference material.
