# M9.06 synthetic recovery harness, successor

H1 from Workhorse review 5BBD25CF changes the expected happy-path ledger only. The R05 isolated_preview operation follows append_admission and precedes append_fit_intent, as specified by recovery spec _02 (A425A853) and already emitted by the unchanged reference model (373CC82C). The original 34 non-happy cases and the ledger schema are unchanged. The new fixture source pins the _03 ledger in LF form, matching the repository checkout bytes.

Use the successor fixture module for any later authorized focused check. Integrate it in place of the earlier fixture module before broad discovery so CI selects the corrected expectation. The published original fixture and ledger remain available for provenance. No model or runtime change. Fixtures remain unrun, and the original harness limits continue to apply.
