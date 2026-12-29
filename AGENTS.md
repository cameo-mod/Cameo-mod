# Cameo shared agent entry point

## Before editing

Current human task instructions remain controlling. Existing assignments remain in effect until explicitly changed. Read `docs/WORKFLOW.md` for roles and `docs/AGENT_WORKSPACE.md` for the coordination procedure and activation status. Use the merge sequence below.

1. Plan the work first. Confirm the requested outcome, approved revision, writable files, exclusions and current owner. Inspect the checkout, branch, remotes, worktrees, related issues and pull requests before starting new work.
2. Read `docs/TASK_INDEX.md` and the relevant sections in `docs/README.md`. Use `CLAUDE.md` for the checklist and `docs/AGENT_CONTRACT.md` for the full technical rules. Verify dated claims in `docs/HANDOFF.md` against the current task and source. Report a conflict before taking the affected action.
3. Use `docs/design/ROADMAP.md` for project context, `docs/design/BALANCE_PROGRAM_PLAN.md` for balance work and `docs/design/AI_MASTER_PLAN.md` for AI work. Confirm the current priority with the maintainer. A planning document cannot assign write access.

## Ownership

A Project item is a coordination record, not an atomic lock. Aedis's designated coordinator agent approves task claims and reviews work. Blackrobe takes over when that agent runs out of quota. Record the active approver and explicit takeover/handback per `docs/AGENT_WORKSPACE.md`.

Keep one task record per outcome. Identify the owner, approver, base revision, affected files, dependencies, expected validation and runtime impact. Read-only research can overlap and needs no branch. Use an isolated branch and worktree for each writer. Stop and contact the approver if write scopes overlap or the assignment is missing, ambiguous or stale.

Use the GitHub Project claim procedure only when activation is explicitly recorded in both `docs/AGENT_WORKSPACE.md` and the Project README and the task has been migrated. For those tasks use the linked issue or draft item to record the approved claim, contributor, scope and expiry. The existence of a board or issue form grants no permission. Expiry never transfers ownership. The approver must inspect the work, release or reassign it explicitly and record any handover.

## Git and worktree isolation

- Never perform agent work in another person's dirty checkout or another task's worktree.
- Create an isolated worktree from the approved base ref. Re-check the base and active claims
  immediately before the first edit.
- Follow the branch convention approved for the task. Include the task number and a short description, for example `123-fix-description`. Use a prefix if required.
- For an activated Project task, obtain approval for the write claim before creating the empty claim commit. Push the branch to the agreed remote only with explicit permission. If the required push is unavailable or unauthorized, remain read-only and report the blocker. A local branch alone cannot establish the claim.
- Stage named paths only. Never broadly stage, reset, clean, restore, rebase, delete, or move work
  that may belong to another person or agent.
- Keep each branch to one sentence-worth of purpose. Before an overnight handoff, publish a draft
  pull request or provide a recoverable commit/patch reference as authorized by the human owner.
- Aedis's designated agent (or Blackrobe during quota fallback) approves technical readiness
  within the human-authorized scope. An agent may execute an explicitly authorized merge, but
  cannot expand that authority or infer it from green checks. Preserve explicit
  HOLD, no-merge, and review-only instructions.
- Obtain independent review of the exact change. When an agent reviews work by another agent, use a different model.
- Only the coordinator designated by `docs/WORKFLOW.md` may merge to master or run A/B tests. The exact revision requires independent review by a different model than the author. Then run the full local suite and have the maintainer playtest the revision. Only after those checks pass may the coordinator perform an authorized merge. This order takes precedence over `docs/WORKFLOW.md` §3 until that section is corrected. A/B tests measure behaviour only. They do not determine merge eligibility. Recheck a changed revision. Passing checks alone grant no merge or publication permission. Respect all holds and review-only instructions.

## Engine and validation boundaries

- Use the engine source and revision specified in `mod.config`. Treat `engine/` as a fetched build input. An engine change needs its own task, pull request, reviewed commit and successful engine tests before a separate mod pin update. Obtain explicit maintainer approval before changing `mod.config`, `ENGINE_VERSION` or `engine/VERSION`.
- Plan local validation with the maintainer. Use the checks routed by `docs/TASK_INDEX.md` and `docs/AGENT_WORKSPACE.md`. Get explicit approval before starting a game, an A/B measurement or a full validation run. Respect the approved resource limits and stop only processes you started.
- Do not run `--check-yaml` or `make test` on your own initiative. The test target invokes the YAML checker. If those checks are requested, report new, resolved and pre-existing errors against the agreed baseline. YAML validation cannot establish that the game boots.
- Check the actual run for the revision in GitHub Actions before claiming a CI result. A workflow file alone cannot establish that a run occurred. Do not change CI without explicit approval. CI status does not activate the Project procedure.
- Report source review, build, boot and game results separately. Identify any missing checks. The maintainer decides gameplay and visual acceptance.

## Handoff and communication

- Put durable decisions in the relevant repository document and implementation evidence in the pull request. Keep ownership and status in the task record.
- Report the revision, checks, outcomes, blockers and remaining decisions. Avoid duplicate status records. A communication tool cannot authorize a change.
- Keep credentials, private messages, private account details, machine-specific paths and internal coordination details out of public reports, logs and repository files.
