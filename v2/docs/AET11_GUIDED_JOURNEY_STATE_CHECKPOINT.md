# AET-11 Guided Journey — work package 2 source checkpoint

Approved plan: [AET11_GUIDED_JOURNEY_PLAN.md](AET11_GUIDED_JOURNEY_PLAN.md).
Audit: [AET11_GUIDED_JOURNEY_AUDIT.md](AET11_GUIDED_JOURNEY_AUDIT.md).

## Implementation

- Initial pure state model: `b68db6626ee439a4ad92050ba7254d37fbeccf88`.
- Scoped readback and recovery precedence: `7b911513a28b7733cb12814b490fd3009d6388d2`.
- Exact original-reader mutation fence across workroom navigation and Studio reconnect: `fe29579157c4b46773c52f178cc21aab5bd09a53`.
- Confirmed embedded Knowledge/MCP outcome coordination: `38a0d02644b6581266e0c8dd780bb9dd0e8a849f`.
- This checkpoint further checks delivery planning identity, ordinary repair root identity and exact MCP invocation conflict, and adds terminal/readiness regression assertions.

The scoped projection uses existing authenticated ProductClient reads and existing readback validators. It has no persistence authority, dispatch, automated approval, source write, background mutation or timer-based orchestration. A failed or uncertain readback is not actionable. Active inference metadata is evidence of a recorded lease only; no inference from absence or fabricated role progress. Independent reviews, bounded repair, recheck and delegation remain separate existing Host contracts. Runtime/product acceptance and delivery remain unavailable.

The browser session ledger retains a project-keyed original readback callback, not consent or a mutation callback. It is retained across workroom remount, project switch and Studio reconnect within the same browser application. It is not persisted to disk and does not survive a full browser process/page restart; a fresh browser reconstructs authoritative Host state. If the captured authenticated reader cannot reauthenticate after a connection change, reconciliation remains fenced rather than substituting an unrelated read. This is not a new durable operation journal. Optional confirmed capability requests now share the same fence and scoped readback; no raw Knowledge search response can be reconstructed from bounded lease metadata alone. Existing preview and exact confirmation contracts are unchanged.

## Evidence and remaining acceptance

Isolated deterministic development check: Node v22.16.0, two mutation ledger tests passed (2/2, no failures). Both copied test/source files were verified by Git blob SHA before execution: `c0c5fe33ce40a62eb8afe4d20af7d583048a1a0d` and `757909aa725fc139ad2ab656e8759ebe09afaed4`, respectively. This is not an owner-host or UI integration result. Full frontend typecheck/build, the journey-model suite and real Host/browser evidence have not run here; remote checkout cannot be cloned in this environment. No owner-local validation requested at this intermediate source checkpoint.

The pure state projection, scoped readback and browser-session uncertainty mechanism are available for package 3 integration. The ordinary journey is not yet wired to the visible interface. Package 3 must use the same projection and existing handlers; avoid duplicate fetch loops or unguarded navigation. Package 4 simplifies controls, package 5 consolidates regression and actual owner usability evidence including reconnect, stale, blocked, and project-isolation paths. Any integration findings are repaired within the approved plan, never by removing an acceptance requirement. Preserve the existing Calculation Journal data and model pins. No merge, AET-11 qualification, AO6, cutover or execution promotion.
