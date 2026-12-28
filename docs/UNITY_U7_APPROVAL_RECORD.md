# Unity U7 approval record

**Scope:** design progression only for the Unity `6000.7.1f1` trusted-fixture qualification path.

The owner approved the exact U7 design documents and explicitly did not authorize Unity execution,
package fetching or generated-code execution. This record is a bounded document binding only; it is
not a runtime admission and cannot open `ExecutableViaRegistry`.

| Artifact | SHA-256 |
|---|---|
| `UNITY_RUNTIME_QUALIFICATION_PLAN.md` | `DB52F2CEE89980496C0ADA84C7D662F989775DC8064B9FD4EAC4C4FE7674502B` |
| `UNITY_RUNTIME_QUALIFICATION_SECURITY_AMENDMENT_DRAFT.md` | `4075DF15C6834F9EF98EDB7C75BB87B2F0240C6632E5DCBFC450E3DBF0170846` |
| `UNITY_TRUSTED_FIXTURE_QUALIFICATION_RUNBOOK.md` | `F4B5F117A7AA6D9D17819C9843A29E7AFA872836B8C9F49287D5D5F669F1B099` |

## Boundary

- U8 has not run.
- No Unity editor or player was started by this approval.
- No package, license or documentation fetch was authorized.
- No generated source may be built, tested, imported, launched or promoted.
- U8 requires a separate owner authorization naming the exact fixture, offline package cache,
  toolchain, evaluator, host and immutable digests.
