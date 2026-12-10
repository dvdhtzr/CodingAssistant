# Agent knowledge and tool integration — delivery plan

Status: development branch; no production promotion.

Baseline: 25f6f9607c8ce66d1832e76f918cbe1c8ceb5b64
(owner reported V8_D12_COMPACT_REVIEWER_BUDGET_PASS).
The accepted compact budget was 47234 estimated context tokens, not a
qualified allocation or semantic competence result.

## Reprioritization

The owner requested faster progress toward RAG and MCP for the agents.
Preserve the D12.4 investigation branch at
5dab776bbd1aae2947ed014c3381935c09c699d7. Its optional alias transport
failed the format stage and is not included here. No alias validation,
additional prompt optimization or comparative reviewer experiment is a
prerequisite for developing knowledge and tool integrations.

D12.4E3 owner dispatch and F actual comparative model qualification
remain open, not passed or waived. All historical receipts, consumed
authorizations and original classifications remain unchanged. Production
execution stays disabled. Do not authorize generated application
execution, repair, model substitution, paid inference or new actual
inference through this decision. Any real-model or execution admission
continues to require its existing explicit authorization.

This is a successor development branch from the validated compact
baseline, not a merge to main. Review accumulated integration changes
and outstanding promotion gates separately before main merge.

## Delivery order

1. Inspect existing retrieval, source indexing, agent context composition,
   tool registration, permission and telemetry infrastructure. Reuse
   existing abstractions rather than create parallel frameworks.
2. RAG vertical slice: project-scoped ingestion of approved repository
   documentation and requirements; deterministic chunk/source/version
   identity; local Ollama embeddings behind the existing inference and
   authorization boundaries; bounded retrieval and cited context for one
   agent. Use deterministic fake embeddings in automated tests. No actual
   embedding calls without the applicable owner authorization.
3. MCP vertical slice: explicit local server registration, read-only
   capability discovery, project/role-scoped tool grants, bounded results
   and audited invocation through host-owned adapters. Begin with a
   deterministic fixture server; no arbitrary process launch or remote
   endpoint by default. Treat retrieved/tool text as untrusted data.
4. Integrate the two capabilities into one existing agent flow, then
   expand role-by-role based on practical usefulness. Surface provenance
   and tool activity in the existing Observatory when appropriate.

## Acceptance policy

Use narrow unit/integration controls for new behavior, relevant existing
regressions and a single owner-local build/validation gate per coherent
vertical slice. Preserve security boundaries and test project isolation,
denied grants, prompt injection containment, cancellation and provenance.
Do not add standalone qualification ladders for speculative optimizations.
Keep incomplete work and empirical performance uncertainty explicit.
No CI or main merge is authorized by this plan alone.
