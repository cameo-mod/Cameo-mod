# M9.06 slice 1 receipt admission

Scope comes from Addendum 06_02 (`E46C75AF`), M9.06 L4–L5, and queue C1. The source and synthetic fixtures start from Codex CLI's static-GO recorder-v2 validator (`0BB16A7B`, Workhorse review `DF06E449`). The recorder-v2 feature pin and canonical game receipt v1 are preserved.

| M9.06 acceptance item | Slice 1 |
| --- | --- |
| Valid DEV receipt | `prepare_receipt` matches the approved launch, terminal facts and exact sealed inputs. The existing validity judge must return VALID. `validate_pending` recomputes and compares the canonical receipt bytes. |
| Invalid or interrupted attempt | Refuse incomplete or unsafe terminal evidence, invalid match outcome, torn or mismatched streams, wrong build/roster/recorder contract, or altered receipt. A receipt can omit exposures only on an explicit clean no-producer close. |
| Duplicate game ID or restart | `classify_receipt` checks the trusted logical slot and attempt ordinal against verified campaign history. A reused UID with a different slot or sealed evidence, a new UID for a consumed slot, and any retry of a prior launch are refused. A new slot requires a strictly greater receipt sequence. |
| Idempotent re-apply | An exact redelivery of a completed job returns no admission. The comparison includes original plan, terminal, digests and receipt, and works after later jobs completed. A pending job belongs to the runner's locked recovery path. |
| Fit, retirement and promotion | Deferred. The validator returns a decision only. Exact identity, runner custody, lock, journal, first-fit preview/delta, active receipt retirement and manual accepted-snapshot promotion remain separate work. The approved recorder-v2 build and GameUid restart behavior still need runner proof. |

The runner must supply protected launch metadata and verified history scoped to the campaign under its publication lock. An empty history means a verified new campaign. Store an admission in completed history only after a verified completion. Before the runner is released, it must replace or reopen the legacy `post_game_learn_all.py` route under a reviewed binding. Active and retired receipt names and the candidate/manual promotion paths remain as specified by M9.06. No runtime entrypoint calls this slice.

Offline fixtures extend the prior validator suite with exact redelivery after later completion, invalid bytes on redelivery, interrupted closure, duplicate UID with another slot or a resealed payload, restart with or without a completed predecessor, and equal-sequence/corrupt-history refusal. Fixtures are authored and unrun.
