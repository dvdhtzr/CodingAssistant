# G1 — Protected Observatory capture ADR (approved for implementation)

**Status:** Owner approved design and bounded G1 security qualification on 2026-12-05. Production composition implementation and validation authorized; default Operational and explicit per-project opt-in remain mandatory. Applies to v2, not v1. Read alongside AGENT_OBSERVATORY_PLAN.md §§4–7, LOGGING.md and ARCHITECTURE.md.

## Decision requested

Approve the following bounded design for AO2 Detailed/Full Protocol capture. Approval authorizes the implementation of this design, not native tools, streaming transport, autonomous execution, export to an external destination, or release. Actual content collection stays disabled until the implementation passes its security and owner-local gates and the owner opts in for an individual project. No retroactive capture.

## Boundary and threat model

The owner-local Host is the only capture authority. Model messages, tool arguments/results, source, provider responses and errors are untrusted and may contain credentials, prompt injection, other-project data, executable markup, nested JSON and unusually large inputs. Protect against malicious local web origins, stolen/expired sessions, substituted project/capture IDs, stale consent, unsafe paths, oversized data, quota exhaustion, corrupt records, partial writes, restart, concurrent policy change and accidental disclosure through logs, browser storage, exports or backups. An administrator or compromised owner OS account remains outside the confidentiality guarantee; DPAPI does not protect against malicious software running as the same Windows user.

## Storage and key management

- Keep normal activity, job records, logs and SignalR unchanged: identifiers, enumerated codes, counts and timing only. Protected data goes through a dedicated Application capture port and an Infrastructure-owned SQLite module, not into the existing activity payload.
- Use additive capture/policy tables in the existing owner-private v2 database. Project foreign key with cascade, exact invocation/round/tool association, monotonic policy revision, creation/expiry UTC, content classification, omission/truncation flags, length and encrypted payload. No secret or raw text in an index, query or error. Metadata remains queryable; content read separately. Existing EF migrations and deletion tests apply.
- Encrypt sanitized content before persistence using AES-256-GCM with a fresh random 96-bit nonce per record and a 128-bit tag. Authenticate project, capture ID, invocation/round identity, schema/policy revision and classification as canonical associated data; verify before decoding. Generate a random master key, protect with Windows CurrentUser DPAPI in the existing private data-directory boundary, separate from owner authentication credentials; no plaintext key on disk or in configuration/logs. Refuse capture if key or storage permissions cannot be established. No silent plaintext fallback, no password exported with data. Linux/macOS protected content remains unavailable until an explicitly approved key-storage design and platform tests; Operational remains available. Key loss is content unavailability, not authority to reconstruct data. Key rotation and backup/restore limitations documented before release; no claims of forensic deletion.
- No protected capture queue that can grow unbounded. Keep capture buffers bounded and lifetime short; never block on a connected browser. If persistence fails, stop optional capture, report safe gap/unavailable metadata where possible, preserve engineering outcomes. Test latency, disk full, concurrent revoke, crash/restart, ciphertext corruption and authentication failures before enablement.

## Recording policy and limits (proposed values)

Default Operational, including bounded lifecycle metadata only. Detailed and Full Protocol are owner-only, explicit per project, separate from workspace and execution flags. Detailed permits sanitized selected instructions, context, response and tool contents. Full Protocol additionally permits sanitized actual provider-native JSON fields and permitted message bodies; never authorization headers, private thinking, raw envelope credentials or reconstructed historical JSON. Capture records have policy revision and level at write; policy snapshot cannot override immediate revocation.

| Limit | Proposed default / maximum |
|---|---|
| Metadata history | 30 days / 256 MiB per project for optional diagnostics only |
| Protected content | 7 days / 512 MiB per project |
| Global optional diagnostic quota | 2 GiB |
| Single capture | 2 MiB maximum before encryption, reject or explicitly truncate at safe boundary |
| Future transient round buffer | 256 KiB maximum, no content streaming until AO3/G2 |
| Initial export | Bounded JSON, metadata-only default, no automatic transfer |

Never evict authoritative engineering/approval/lease/activity records to enforce optional diagnostic quotas. AO2 initial operational events in the ordinary activity ledger follow its existing lifecycle; retention for independent optional history is a separate implementation obligation, not claimed by those events. Enforce content quota atomically at admission to capture; limit request, list, detail and export sizes, expire with bounded cleanup, deny reads after expiry even before cleanup. Revocation immediately denies new capture/read/export, invalidates cached policy and in-flight write admission; do not silently retain plaintext in buffers. Purge separate from revoke, audited by IDs/counts; SQLite WAL, backups, encrypted remnants and OS deletion are not forensic erasure guarantees.

## Sanitization

Allowlist structural fields and safe enums before serializing. Never store authentication headers, browser bearer tokens, owner token, key material, raw request URL/query string, system-private paths, unrelated project references, model thinking or arbitrary exception messages. For permitted free text, bounded secret-pattern and known-value redaction plus contextual source/identity authorization; suppress ambiguous or unclassifiable segments rather than presume safe. Apply before persistence and again at read/export as appropriate. Nested JSON and split credentials require complete bounded assembly; do not emit unredacted partial chunks. Mark omitted/redacted/truncated accurately; never claim byte-identical raw content. Sanitization cannot guarantee all possible secrets are recognized, which is why access and storage protection remain mandatory.

## API, consent and lifecycle

Owner-authenticated, same-origin loopback only; every capture read, recording policy mutation and export is project-scoped and resolves exact linked records in the authorized project. Reject cross-project ID substitution without exposing existence. No-store, typed bounded DTOs, text rendering only, no browser persistent content cache or credentials in URLs. No capture content on ordinary SignalR notifications. Separate explicit owner action to change recording policy using revision checks and confirmation explaining sensitive local persistence; record safe audit event. Audit capture read, export, policy change and purge by IDs/counts only. Existing auth/CSP and no-execution control remain binding. Export requires explicit authorization and current policy, local sanitized JSON only; do not bypass a revoke by exporting an older capture. No automatic uploads. Recheck policy and identity immediately before delivering content; on failure return safe unavailable/denied response.

## Acceptance and negative tests before any enablement

1. Default Operational and flag-off: no protected rows, raw bodies, capture side effects or content endpoint success; legacy inference/tools behavior unchanged.
2. Invalid, expired, missing authorization; cross-origin bootstrap; project/capture substitution, stale policy revision and revocation during write/read/export fail closed.
3. Canary secrets in prompts, source, nested objects, tool results, errors and split chunks are absent from ordinary logs/activity/job records, stored plaintext, readback and exports; uncertain segments suppressed; untrusted HTML never executed.
4. Key unavailable/wrong owner, corrupted ciphertext/tag, swapped associated data or row identity, nonce uniqueness and no plaintext persistence. Private file permissions and Windows DPAPI verified; unsupported platform disabled.
5. Quota, oversized payload, disk full, cancelled write, retention expiry, purge, project cascade, restart recovery and encrypted-remnant limitations. No alteration to business results or replay.
6. Exact content association to transmitted request/response round with content-level/omission markers; full actual SE fixture and terminal rejection; no invented history or captured private reasoning.
7. Performance relative to section 9 of roadmap; optional failures cannot change admission, validation or commit. No streaming or native tools until separately approved G2.

## Alternatives considered

Plaintext private SQLite rejected: permissions do not protect copied database/backups or WAL. Generic raw request logging rejected: violates logging policy, leaks credentials, bypasses consent. Separate hosted telemetry rejected: local-only boundary and extra process. Full protocol capture by default rejected: unnecessary exposure. Separate private file store considered, but initial SQLite module keeps explicit project association, deletion and lifecycle enforcement in one infrastructure boundary.

**Owner decision (2026-12-05):** “Approve the G1 Protected Observatory Capture ADR as proposed. Proceed with its implementation according to the authoritative roadmap. Keep protected content collection disabled until security qualification and explicit per-project opt-in. Continue until owner-local validation or a genuine authorization gate is required.” This approves the design, not collection, G2, AO3, merge or execution. The implementation must enforce the closed gate until security qualification and explicit per-project consent. G2 and full AO2 acceptance remain independent.

**Owner qualification decision (2026-12-05):** “Approve G1 within the documented qualification limits, accept SQLite SQLITE_FULL as disk-full evidence, defer independent wrong-account DPAPI qualification until G3, and proceed with production integration and AO2 closeout. Preserve explicit per-project consent and all security safeguards.” Actual physical volume exhaustion, power loss and independent wrong-account DPAPI were not tested; no claims to the contrary. G3 must revisit the deferred different-account qualification. Production protected availability is an additional default-off Windows-only switch; it never changes a project policy. Explicit separate offline one-time key initialization on an already migrated private database creates a non-overwriting initialization receipt before the key. Missing/corrupt key or receipt fails closed; no automatic replacement. Explicit revision-bound project consent remains independent. Integration runtime acceptance passed at `4d38a1bce2b54599dcc08e64fb40eeac354fef6a` (owner-reported `AO2_PRODUCTION_CLOSEOUT_PASS`); no G2, merge, execution or cutover authorization.
