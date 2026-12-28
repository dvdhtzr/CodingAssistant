# New-chat handoff prompt: RAG language-expert implementation

You are continuing work in `C:\Users\dvdht\source\repos\CodingAssistant`.

Read `AGENTS.md`, `README.md`, `docs/CURRENT_HANDOFF.md`, `docs/ROADMAP.md`, `docs/SECURITY.md`,
`docs/EXECUTION_PROMOTION_REQUIREMENTS.md` and `docs/RAG_LANGUAGE_EXPERT_ROADMAP.md` before changing
behavior.

## Mission

Continue implementing the owner-approved RAG roadmap for language-expert agents. The goal is governed,
version-aware retrieval of approved official documentation for Python, C#, JavaScript/ECMAScript and Rust.
This is retrieval, not model training. Preserve local-only inference, exact owner approvals, immutable
source/project/run bindings, durable evidence, no agent browsing, no cloud fallback and the closed
generated-execution gate.

## Current repository state

- Branch: `fix/aei1-review-findings`.
- Latest pushed commit before this handoff: `117fced9`.
- The roadmap is `docs/RAG_LANGUAGE_EXPERT_ROADMAP.md`.
- The current knowledge foundation already provides approved source versions, hashing, local Ollama
  embeddings, bounded cosine ranking, role budgets, citations, model-digest checks, revalidation and
  durable influence evidence.
- The console-feel UI redesign and AEI review/security milestones are complete and validated.
- No generated application execution may be enabled.

## Work begun in this session

Phase 1 has started with a new host-owned domain contract:

- `src/CodingAssistant.Domain/Knowledge/ProjectLanguageTarget.cs`
- `tests/CodingAssistant.Domain.Tests/ProjectLanguageTargetTests.cs`

It requires an explicit language, valid language version, runtime family and stability, and produces a
canonical binding digest. It is not yet persisted to `Project` or wired into retrieval identity.

## Next implementation order

1. Run the targeted domain tests and formatting checks.
2. Add persistence for `ProjectLanguageTarget` with an explicit project revision/change path.
3. Expose the target through the authenticated project contract without allowing model-supplied values.
4. Bind the target digest into role knowledge work identity and retrieval approval.
5. Add refusal tests for missing target, stale target, changed target and version substitution.
6. Then implement the read-only official documentation registry.
7. Do not implement network fetching until the registry, snapshot contract and security amendment are
   separately reviewed and approved.

## Collaboration rhythm

After every implementation slice:

- add or update targeted tests;
- give the owner one complete Windows PowerShell block beginning with
  `Set-Location 'C:\Users\dvdht\source\repos\CodingAssistant'`;
- capture output with `Start-Transcript` and copy it with `Get-Content -Raw $log | Set-Clipboard`;
- inspect `git diff --check` and status;
- continue to the next slice after the owner returns results.

Never merge `main`, start hosted workflows, run generated code, add cloud-model dependencies, or weaken
existing acceptance gates.
