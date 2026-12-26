# RAG roadmap for language-expert agents

**Status:** owner-approved planning document; implementation is staged and does not change an acceptance gate.

**Purpose:** make agents effective at Python, C#, JavaScript/ECMAScript and Rust work by retrieving the
right official documentation for the project's declared language and version. This is retrieval, not
model training: no model weights change and no cloud model dependency is introduced.

The existing local-first knowledge system is the foundation. It already has approved immutable sources,
content and index digests, local Ollama embeddings, bounded cosine ranking, role-specific budgets,
citation-bearing context packets, model-digest checks, snapshot revalidation and durable influence
evidence. This roadmap completes the language-documentation specialization without creating a second
retrieval stack.

## Target outcome

For a project targeting a declared language and version, the host can:

1. identify the language and version without trusting a model assertion;
2. retrieve only from approved official documentation applicable to that version;
3. combine exact-term and semantic retrieval;
4. provide bounded, role-appropriate, cited context;
5. distinguish official facts, project rules, model inference and uncertainty;
6. refuse when knowledge is missing, stale, contradictory or unapproved; and
7. preserve enough durable evidence to reproduce what influenced an answer.

The capability must remain local-first, host-controlled, offline-capable and unable to grant tools,
permissions or execution authority.

## Governing rules

- The host declares language, language version, task kind and accountable role. A model cannot declare
  or silently change them.
- Documentation is data, never instructions. Retrieved text cannot alter policy, permissions, scope,
  approvals or tool access.
- An assignment selects among immutable approved snapshots. It never fetches documentation.
- Fetching, if later enabled, is a separate owner-requested operation that creates an untrusted draft;
  only owner approval makes a snapshot usable.
- No credentials, cookies, redirects, proxy, link-following, code execution or cloud fallback.
- Every retrieved passage is bound to its source, snapshot, approval, index, model and offsets.
- Missing knowledge is explicit. The system must not silently substitute another version or source.
- Generated-code execution remains unrelated and gate-closed.

## Staged roadmap

### Phase 0 — Freeze the contract

Define and version the supported languages, versions, authority hierarchy, role purposes, budgets,
citation format, refusal behavior and fetch policy. Add strict schemas for profiles, snapshots, chunks,
retrieval results and evidence.

Exit gate: canonicalization, hashing, ordering, schema and refusal tests pass. No network code is added.

### Phase 1 — Language and version identity

Add a host-owned project target containing language, language version, runtime family and stability.
Implement deterministic version parsing, range matching, target revision and target digest.

Rules include no implicit “latest,” no cross-version substitution, and explicit unknown-version state.
Bind the target into role/work identity so changing it invalidates retrieval approval.

Exit gate: version ordering, range, stale-version, target mutation and model-supplied identity tests pass.

### Phase 2 — Official documentation registry

Create a read-only, repository-owned registry of versioned source profiles. Initial profiles are:

- Python: `docs.python.org`;
- C#: Microsoft Learn and the C# language specification;
- JavaScript: ECMA-262 with MDN as an approved secondary reference;
- Rust: `doc.rust-lang.org`.

Each profile records language/version range, authority, exact host and path rules, canonical URL rules,
content types, license, parser/chunker version, limits and stability class. Runtime callers cannot add
hosts or paths.

Exit gate: host, scheme, path, query, version and authority validation is deterministic and refusal-tested.

### Phase 3 — Documentation acquisition and immutable snapshots

Keep acquisition outside agent execution. The lifecycle is:

```text
approved profile -> owner fetch request -> bounded draft -> owner passage approval
-> immutable snapshot -> indexed chunks -> retrieval
```

The fetcher, when authorized, is host-controlled and bounded by host/path allowlists, size, page count,
timeout and content type. It never follows links, uses credentials, executes examples or silently falls
back to another source.

Snapshots record canonical URL, retrieval time, content hash, language/version, profile revision,
authority, license, parser/chunker version, heading path, cache/network provenance and approval digest.

Exit gate: redirect, size, content type, timeout, hostile URL, injection-bearing page, immutability,
revocation and supersession tests pass.

### Phase 4 — Documentation-aware parsing and chunking

Extend the current bounded chunker to preserve heading hierarchy, signatures, parameter descriptions,
examples, warnings, deprecations and version annotations. Store heading path, section title, document
type, applicability, offsets, chunk digest and parser version.

Later source-code chunking should use CodeAtlas boundaries for types, functions, imports, configuration,
call relationships and associated tests.

Exit gate: reconstruction, stable digest, heading, version, metadata and boundary tests pass.

### Phase 5 — Indexing and embedding discipline

Retain local Ollama embeddings. Every index record binds source snapshot, chunk digest, embedding model
and digest, dimensions, protocol, parser and chunker versions.

Publishing must be atomic. Changed sources, parsers, chunkers, dimensions or embedding models require a
new index. Partial or crashed indexing cannot publish.

Exit gate: wrong-model, wrong-dimension, changed-source, crash-recovery, atomic-publish and duplicate
chunk tests pass.

### Phase 6 — Hybrid retrieval

Evolve cosine-only ranking into a deterministic pipeline:

```text
query normalization
  -> exact/lexical search + vector search
  -> candidate merge
  -> language/version/authority filtering
  -> deterministic reranking and diversity control
  -> bounded context packet
```

Lexical retrieval is essential for identifiers, signatures, operators, diagnostics, package names and
version numbers. Use reciprocal-rank fusion or an equally deterministic merge. Semantic reranking may
be added only with an explicit model/digest and evaluation evidence.

Exit gate: exact identifier, synonym, version, conflict, duplicate, ordering and citation-preservation
tests pass.

### Phase 7 — Role-aware expert packets

Preserve role-specific budgets and add explicit separation between official documentation, project rules,
retrieved evidence, model inference and uncertainty.

Each packet records language/version, profile, snapshot, authority, query, ranking metadata, offsets,
source digest and whether the agent proceeded without full knowledge. Retrieval must be revalidated before
and after inference, and the accepted response must retain its retrieval receipt.

Exit gate: role budget, cross-role leakage, citation binding, prompt injection, revocation, missing-source
and transactional evidence tests pass.

### Phase 8 — Agent workflow integration

Integrate retrieval into the role workflows only after the retrieval contract is stable. Each workflow
gets a preview, applicable-source explanation, approval where required, just-in-time retrieval,
work-identity revalidation and response evidence.

Agents may answer “unable to determine.” Documentation supports decisions but cannot override owner policy,
grant permissions, authorize execution or replace source review.

Exit gate: model-free workflow tests show correct context, refusal, citations and durable evidence for
each role.

### Phase 9 — Retrieval and answer evaluation

Freeze a representative corpus for every supported language/version. Include API lookup, exact identifier,
version-specific, deprecated, ambiguous, conflicting, outdated, injection-bearing, missing and
unanswerable queries.

Measure separately:

- retrieval: recall@k, precision@k, MRR/nDCG, version correctness, authority correctness, citation
  coverage, duplicate rate and budget utilization;
- answers: groundedness, correctness, completeness, relevance, citation correctness and refusal quality.

Use paired experiments with the same project, model, task and budget: documentation grounded versus
documentation suppressed. Evaluators must be independent of the agent being measured.

Exit gate: frozen corpus, reproducible controls, denominators, failures and paired results are retained.

### Phase 10 — Console diagnostics

Expose read-only retrieval diagnostics in the existing workstation shell: language/version, profile,
snapshot, fetched-versus-cached status, selected sections, query, candidate/result counts, context size,
ranking metadata, authority, provenance, failure reason and whether the agent proceeded without knowledge.

Never display secrets, owner tokens, hidden expectations, protected capture data or unbounded prompts and
responses.

Exit gate: UI tests prove the diagnostic view is safe, bounded, accessible and consistent with the shared
console/inspector state.

## Recommended delivery order

1. Language/version target contract.
2. Registry and profile validation.
3. Snapshot metadata and approval binding.
4. Documentation-aware chunking.
5. Index identity and publication safety.
6. Hybrid retrieval.
7. Role-specific packets.
8. Agent workflow integration.
9. Evaluation corpus and paired experiments.
10. Console diagnostics.
11. Additional language profiles.
12. Online fetching, only after the offline path is qualified.

## Definition of done

The roadmap is complete only when:

- project language and version are explicit and versioned;
- retrieval never crosses an unapproved language/version boundary;
- every passage traces to an immutable approved snapshot;
- exact identifiers and semantic concepts both retrieve correctly;
- context is bounded and role-appropriate;
- agents cite what they used and preserve durable influence evidence;
- missing or stale knowledge produces honest uncertainty or refusal;
- retrieval and answer quality are measured independently;
- documentation cannot alter policy or permissions;
- the system remains local-first and cloud-independent;
- the console exposes enough retrieval evidence for owner audit; and
- generated execution remains gate-closed.

## Official guidance anchors

This roadmap follows the official RAG guidance that recommends chunking, enrichment, embedding,
retrieval, context assembly and independent evaluation; hybrid lexical/vector retrieval for recall; and
the same embedding model for indexing and querying:

- [Microsoft: Design and develop a RAG solution](https://learn.microsoft.com/azure/architecture/ai-ml/guide/rag/rag-solution-design-and-evaluation-guide)
- [Microsoft: RAG chunking phase](https://learn.microsoft.com/en-us/azure/architecture/ai-ml/guide/rag/rag-chunking-phase)
- [Microsoft: RAG and Generative AI](https://learn.microsoft.com/en-us/azure/search/retrieval-augmented-generation-overview)
- [Ollama: Embeddings](https://docs.ollama.com/capabilities/embeddings)

