# DEVUI-1 — Microsoft Agent Framework DevUI compatibility spike

Status: **source-level compatibility investigation only; runtime proof not yet qualified**.
Date: 2026-12-16.
Branch: `feature/devui-1-compatibility-spike` based on remote `main`. This branch is intentionally isolated from any ongoing owner-local EF7 changes.

## Owner outcome

Observe **real** messages, recipients, handoffs, model rounds, tool activity and reviewer corrections between CodingAssistant agents, from an agent's Engineering Floor panel, without replacing CodingAssistant orchestration. Do not manufacture conversational turns from chronological activity entries.

## Evidence inventoried

CodingAssistant:
- `v2/src/CodingAssistant.Web/src/observatory/Observatory.tsx`: project-scoped live/debugger/history/recording/workflow views, shared event selection, and existing protected content inspection.
- `v2/docs/AGENT_OBSERVATORY_PLAN.md`: read-only Mission Control, Agent Debugger, Workflow Explorer, AO1–AO5 history and six-agent observation.
- `v2/docs/AGENT_OBSERVATORY_G1_ADR.md`: default Operational metadata-only capture, explicit per-project Detailed/Full Protocol opt-in, encryption, recheck of read authorization, bounded size, expiry and audit.
- `v2/docs/AO5_IMPLEMENTATION_PLAN.md`: explicit persisted sender/recipient/reference edges only; no chronological inference of causality, and no automatic execution controls.

Microsoft (documentation reviewed 2026-12-16):
- .NET package and security: https://github.com/microsoft/agent-framework/blob/main/dotnet/src/Microsoft.Agents.AI.DevUI/README.md
- API and lifecycle/event mapping: https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/ui/devui/api-reference
- Trace limitations: https://learn.microsoft.com/en-us/agent-framework/integrations/by-component/ui/devui/tracing

DevUI's .NET hosting normally registers Agent Framework agents plus its Responses/Conversations APIs; `AddDevUI`/`MapDevUI` are not a read-only arbitrary event-stream plug-in. Its entity endpoints may expose system instructions/tool definitions/model IDs. Standard response endpoints can **run** agents. The supplied DevUI middleware sets `frame-ancestors 'none'` and `X-Frame-Options: DENY`; iframe embedding is not a viable default. The tracing panel consumes Agent Framework OpenTelemetry spans, not unstructured application events. Source-level compatibility does not prove that DevUI will display native CodingAssistant exchanges.

## Tested versus untested

| Question | Evidence so far | Status |
| --- | --- | --- |
| Can DevUI run locally with ASP.NET Core? | Official .NET README | Documented, not executed in this environment |
| Can DevUI attach directly to the existing CodingAssistant runtime? | DevUI hosting and API requirements vs custom CodingAssistant orchestration | No direct attachment demonstrated |
| Can DevUI show historic, read-only, authentic inter-agent conversations? | Requires adapter + contract confirmation with representative retained events | **Unproven; primary spike gate** |
| Can the UI appear in an Engineering Floor iframe? | DevUI frame-denial headers | Not supported as documented |
| Are actual full message bodies always available? | G1 defaults to metadata-only; explicit per-project consent needed | No; availability is policy-dependent |
| Can tracing show CodingAssistant execution spans? | DevUI traces originate from Agent Framework instrumented operations | Unproven; no inferred synthetic trace spans |

## Chosen spike boundary

1. First inventory the current local development branch, exact Host conversation read APIs, retained messages, sender/recipient identity, invocation/round/attempt IDs, project isolation, and the Engineering Floor agent panel. Reconcile against main **before implementation**; no assumption that main is the active EF7 working tree.
2. Build a small **read-only, standalone, localhost-only** proof adapter **only if** it can present actual recorded conversations through a supported DevUI conversation-items endpoint without exposing mutation/agent-execution operations or requiring replacement of orchestration. Use a fixed, non-sensitive test fixture first, followed by one owner-consented real local Ollama multi-agent workflow. Do not register mock agents and describe their test chat as CodingAssistant's actual agents.
3. Contract-probe at least: project ID, run, sender, recipient, persisted correlation, ordering, truncation, redaction, expiry/revoke, missing body, failed/retried exchange, and multiple linked conversations. Confirm which DevUI APIs actually support display-only history versus demanding a Responses execution handler.
4. If DevUI cannot meet the read-only historical conversation contract, **stop the DevUI adapter path** and implement the same conversation inspector directly using authenticated Observatory APIs and the existing persistent Engineering Floor panel. DevUI can remain an optional separate local experimentation tool, not a production dependency.
5. Run the owner's consolidated local tests once there is code: exact repository/branch/commit and clean-state checks, .NET format/build/backend/EF, npm lockfile install/unit/build/browser, protected capture authorization/negative cases, exact real host Ollama evidence, browser isolation/accessibility, retention/performance. Capture results to console and clipboard on success **and** failure.

## Safety / non-goals

- No paid/cloud inference; only user-installed local Ollama models.
- No production/generated-source execution; no agent control plane, approval path or delegation authority exposed by a diagnostics adapter.
- No default capture of prompts, responses, tool bodies, system instructions or secrets.
- No unauthenticated raw telemetry exporter, no browser persistent storage of protected text, no copying decrypted captures into a parallel DevUI conversation store.
- No generic `AllowRemoteAccess=true`, no opening to LAN or reverse proxy, no bypass of the existing owner-auth and project-scoped policy checks.
- No DevUI package installation, Host endpoint changes, schema migration, public telemetry server, EF7 source edits, PR merge or CI implied by this document.

## Qualification / go-no-go

**GO** only if a supported, bounded, read-only adapter shows the exact same owner-authorized captured exchange as CodingAssistant for one multi-agent flow, preserves identities and gaps, and meets negative authorization and no-execution checks. It must remain separately launched and local only.

**NO-GO for DevUI-as-viewer** if it requires exposing the live Responses execution surface, leaking prompt data, duplicating decrypted captures, faking turns, adopting Microsoft Agent Framework orchestration, or bypassing the iframe policy. Fallback is a native Engineering Floor conversation inspector driven by the existing Observatory contract.

The spike is **not yet a runtime pass**. The next engineering action is exact local EF7 reconciliation and a bounded proof of the read-only conversation API, not a full framework migration.
