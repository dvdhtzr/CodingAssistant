# Grounding agents in language documentation

**Status: a plan. Nothing on this page is built.** It records the shape of one reusable
documentation-knowledge capability, the contracts it would need, the security rules it must obey, and
the six decisions the owner settled on 2026-12-23. It is subordinate to [AGENTS.md](../AGENTS.md), the
[roadmap](ROADMAP.md), the [AEI roadmap](AEI_ROADMAP.md) and [security requirements](SECURITY.md). It
changes no acceptance gate, grants no permission, and does not reorder the roadmap. Proposed type names
are conceptual and must be fitted to the accepted source when, and if, implementation is authorized.

**Goal.** An agent working on a Python, C#, JavaScript or Rust task should be able to read the exact
official documentation for the language version that project targets, cite it, and be honest when that
documentation is missing, stale or contradictory. This is retrieval, not training. No model weights
change and no cloud model is involved.

**Read on 2026-12-23** against `main` at `0fb4aae8` (merge of pull request 397). The working tree was
**not clean**: `DiagnosticConsole.tsx`, `WorkstationShell.tsx`, `OverviewMap.tsx`, `diagnosticsModel.ts`
and two test files were untracked, and `ProductApp.tsx`, `TeamPanel.tsx`, `product.css`, `package.json`
and `product-foundation.test.ts` were modified. That work is unmerged and unreviewed. It overlaps the
diagnostics step below. The owner decided on 2026-12-23 that it is committed on a branch and reviewed;
until that happens, the step cannot start.

## 1. Most of this already exists

The application already retrieves approved knowledge into a role's context with provenance. The table
says where, so that no second retrieval stack is built beside it.

| Needed | Today | Where |
|---|---|---|
| Immutable approved source versions | Yes | `Domain/Knowledge/KnowledgeSourceVersion.cs` — version chain, supersede and revoke, exact approval phrase `APPROVE KNOWLEDGE <hash>` |
| Content hashing, snapshot identity | Yes | `SourceSha256`, `ApprovalSha256`, `IndexSha256`, per-chunk `TextSha256`; `RequireCurrent` re-derives the approval hash and refuses changed text |
| Chunking | Yes, without metadata | `Domain/Knowledge/KnowledgeChunker.cs` — 1,200 characters, line boundaries, surrogate-safe, offsets into the exact text |
| Embedding and indexing | Yes | `Application/Knowledge/KnowledgeIndexService.cs` with the loopback Ollama adapter in `Agents/Ollama/OllamaKnowledgeEmbedding.cs`; the published index is hashed and crash recovery exists |
| Bounded retrieval | Yes | `Domain/Knowledge/KnowledgeRanking.cs` — at most 512 candidates, 8 passages, 4,800 characters |
| Role-specific policy | Yes | `Application/Knowledge/RoleKnowledgeContracts.cs` — one `KnowledgePurpose` per role, with its own passage and character budget |
| Context packet with citations | Yes | `Application/Knowledge/RoleKnowledgeContext.cs` — each passage enters as untrusted JSON with a `K1`…`Kn` citation id, under a precedence policy, with the model digest pinned |
| Assignment bound to a snapshot | Yes | `Domain/Knowledge/KnowledgeJobGrant.cs` pins source id, version, approval hash, index hash and both model digests, and is rechecked during the call |
| Durable record of influence | Yes | `RoleKnowledgeContextUsed` and one `RoleKnowledgeCitation` event per passage, written in the artifact's save transaction |
| Offline operation | Yes, by construction | Nothing is ever fetched |
| Availability switch | Yes | `CodingAssistant:KnowledgeEnabled`, off by default, refused by `CodingAssistantOptions.Validate` in combinations that are not qualified |

What is missing is narrower than it looks: fetching, a registry of approved documentation sources, an
authority order, a language and version binding, chunk metadata, and the measurement.

## 2. What is missing, exactly

1. **Fetching does not exist and is refused by contract.** `KnowledgeProvenance` is documented as
   "Locator is inert; never fetched". For authoritative documentation it already validates an `https`
   URL with no query and no user information, on a DNS host that is not loopback — but only as a label.
   Today the owner pastes text into the `#knowledge` workspace and approves it.
2. **A page does not fit a source.** `MaximumSourceBytes` is 8,192 bytes for one approved version. A
   single reference page is larger. The cap is part of what the approval hash protects. Decision 3
   settles this: a long page becomes several sources and the cap does not move.
3. **No language and no version.** `Domain/Projects/Project.cs` holds a title, an objective, a request
   id and a revision. Language is inferred only for imported GitHub commits, by
   `Domain/Atlas/ProjectFactCollector.cs` and `Domain/Atlas/RunPlanner.cs`. A target version such as
   "Python 3.13" has nowhere to live.
4. **No classifier, and the query is the owner's.** `KnowledgeJobSelection` carries the query and the
   chosen sources, previewed and confirmed per job. Nothing identifies a language, a version or a task
   and then selects sources by itself.
5. **No source registry.** The nearest existing pattern is `Application/Skills/SkillCatalog.cs`:
   embedded in the repository, pinned by SHA-256, read-only, no import at runtime.
6. **Chunks carry no heading path, canonical URL or parser version**, all of which the context packet
   below requires. Stage B settles this for documentation; the existing chunker is untouched.
7. **No paired measurement.** `benchmarks/tasks.json` drives the M0 harness, which executes untrusted
   code and refuses to run without `--acknowledge-unisolated-m0-risk`. The reusable parts are
   `Investigation/CausalReviewerBenchmark.cs` and the D12 control patterns. The AEI-1 framework is
   specified in [AEI1_IMPLEMENTATION_SPEC.md](AEI1_IMPLEMENTATION_SPEC.md) and has not started.
8. **Rust has no indexer.** CodeAtlas indexes C#, ECMAScript, Java, Python and markup; Rust appears
   only as a file extension and a `Cargo.toml` fact. Decision 6 keeps it that way.

## 3. The broker contract

One capability, not four. Everything below is host-owned. An agent never receives a fetcher, an HTTP
client, a URL, a shell or a choice of source.

The path, in order, with the stage that owns each step:

1. **Subject.** Language, language version, task kind and the accountable role. The host states it; a
   model never asserts it. A missing version is recorded as an explicit assumption or asked about, and
   never guessed silently.
2. **Registry.** A fixed, repository-owned list of documentation source profiles, read-only at runtime,
   pinned the way `SkillCatalog` pins skills.
3. **Fetcher.** Bounded, host-controlled, allowlisted per profile, off unless the owner enables it. Its
   output is a draft, never a usable source.
4. **Snapshot.** The draft becomes an ordinary approved `KnowledgeSourceVersion` with documentation
   metadata beside it, hashed and immutable.
5. **Chunking and retrieval.** The existing chunker and ranking, extended with heading path and the
   other metadata, inside the existing budgets.
6. **Context packet.** `RoleKnowledgeContext` as it stands, with the authority level and applicability
   notes added to each passage.
7. **Answer with provenance.** The existing `K1`…`Kn` citation discipline.
8. **Evaluation.** Independent, paired, and separate from the agents being measured.

Decision 1 fixes where the owner stands in that path: between steps 3 and 4. The host fetches only when
the owner asks it to, the result is a draft, and the draft becomes usable only under the existing
approval phrase. Nothing is fetched during an assignment; an assignment selects among snapshots that
were approved before it started.

### Source profile

A profile is a static description of a place documentation may come from. It is data in the repository,
reviewed like code, and has no runtime edit path.

| Field | Meaning |
|---|---|
| Profile id and version | Stable identity; a change to any field below is a new version |
| Language and version range | Which language, and which language versions this profile serves |
| Authority level | One of the five in section 4 |
| Allowed host | Exactly one DNS host. Not a pattern, not a list the caller may extend |
| Allowed path shapes | The page paths this profile may fetch, version-pinned where the site pins versions |
| Canonical URL rule | How a fetched URL is reduced to its canonical form |
| Content type | The one media type accepted |
| Licence and attribution | Recorded with every snapshot taken from it |
| Parser and chunker version | So a reparse is distinguishable from a refetch |
| Byte and page limits | Per fetch, below the source cap this plan proposes |
| Stability class | For example stable against nightly, or language against browser and runtime APIs |

Initial profiles, as approved families rather than page lists: `docs.python.org` (tutorial, language
reference, built-in types and functions, standard library, HOWTOs, setup and usage, virtual
environments and packaging, deprecations and what's new); Microsoft Learn C# documentation, the C#
language reference, the specification and version pages, and the .NET documentation; ECMAScript as the
normative JavaScript source with the MDN guide and reference beside it, with language features kept
distinct from browser APIs, Node.js APIs and proposals; `doc.rust-lang.org` (the book, the reference, the
standard library and Cargo), with stable kept distinct from nightly.

### Snapshot

A snapshot is what an assignment binds to. It is an approved source version plus the record of where
that exact text came from. It never changes. If a page changes later, a new snapshot is taken and the
old assignment keeps its meaning.

Recorded with every snapshot: language; language version; profile id and version; the URL as fetched;
the canonical URL; retrieval time; the content hash; the source version as the document states it;
heading path; authority level; licence and attribution; whether the content came from the cache or the
network; and the parser and chunker version.

### Role-aware retrieval

Not the whole corpus into every agent. The existing purposes and budgets already express this; the
policy is what each role's retrieval is allowed to be about.

| Role | Existing budget | Documentation suited to it |
|---|---|---|
| Product Owner | 2 passages, 2,400 characters | Plain explanations, terminology, what is feasible, project-level tradeoffs |
| Solution Architect | 4 passages, 4,800 characters | Runtime and packaging architecture, version compatibility, deployment, major choices |
| Technical Lead | 4 passages, 4,800 characters | Maintainability, security, performance, deprecations, compatibility |
| Software Engineer | 4 passages, 4,800 characters | Language semantics, standard library and API references, examples |
| Lead Software Engineer | 2 passages, 2,400 characters | Idioms, edge cases, compatibility — fewer and more normative, not more |
| QA Engineer | 2 passages, 2,400 characters | Documented behaviour, exceptions, boundaries, failure semantics |

The two reviewer budgets stay small on purpose. A reviewer establishes findings from the assigned
source and the acceptance criteria; documentation supports a finding, it does not replace reading the
code.

### What the packet must separate

The packet already distinguishes untrusted retrieved data from approved artifacts. It must also keep
apart, visibly: official fact, project rule, model inference, and unresolved uncertainty. Where sources
disagree, the authority order is carried into the packet and into the answer, not flattened.

## 4. Authority order

Five levels, highest first:

1. Normative language specifications and official references.
2. Official tutorials and explanatory guides.
3. Official ecosystem documentation.
4. Third-party sources the owner has approved by name.
5. General web content, which is **not** a source for an engineering decision and is not fetched.

The stored `KnowledgeOrigin` enum has three values today and is persisted inside hashed provenance JSON
that rejects unknown properties. The level is therefore added beside it under a new protocol tag, so
that sources approved under the earlier protocols keep their exact hashes. Level 5 exists in the model
only to be refused.

## 5. Security and network admission

These rules are the reason this page exists. None of them may be relaxed by an implementation step.

- **Off by default.** Fetching needs its own option, refused by `CodingAssistantOptions.Validate` until
  it is qualified, in the pattern `KnowledgeEnabled` and `McpFixtureEnabled` already use. Configuration
  alone never makes a profile reachable on a real project.
- **Host-controlled.** Agents get no browsing, no HTTP, no shell and no network. The host fetches; the
  agent receives passages.
- **One host per profile, chosen by the host.** The caller cannot choose the host, port, path or
  credentials. The template is `Infrastructure/GitHub/GitHubArchiveDownloader.cs`, which already runs
  with redirects off, cookies off, default credentials off, a fixed origin, a timeout and a streamed
  byte cap, and `Infrastructure/Capabilities/McpFixtureClient.cs`, which adds no proxy, a response
  buffer limit and a linked deadline.
- **Bounded.** Size cap, timeout, one retry, content-type check, no redirects followed.
- **No credentials.** No cookies, no tokens, no authentication of any kind. Only public pages.
- **Nothing downloaded is executed.** Code examples are text. They are never run, built or extracted to
  disk by this capability.
- **No hidden fallback.** If an approved source cannot be fetched safely, the attempt fails and says so.
  It never quietly reaches for another host or an unapproved page.
- **Links are not followed.** A link inside a fetched page is text, not a next request.
- **Fetched text cannot instruct the host.** It cannot change policy, grant a tool or a permission,
  raise its own authority, impersonate the owner or the system, or widen scope. The existing precedence
  policy in `RoleKnowledgeContext` already says this to the model; the tests must prove it with
  fixtures that try, including instruction-bearing and deliberately outdated pages.
- **Documentation hosts are not yet permitted.** [Security requirements](SECURITY.md) today allows two
  outbound hosts, `codeload.github.com` and `api.github.com`. The owner approved amending that page on
  2026-12-23, with online mode off by default even once configured. The paragraph itself, naming the host
  of each profile, is written at the close of stage B — **before** the step that fetches, and not by the
  change that implements it.

## 6. Staged delivery

Each stage ends where it can be stopped. No stage claims a capability it has not shown.

| Stage | What it delivers | What closes it |
|---|---|---|
| A. Contracts | Registry, profile, snapshot and authority records; the disabled option; no network code at all | Schema, canonicalization, hashing, ordering and refusal tests; `Validate` refuses the option |
| B. Python against fixtures | The `docs.python.org` profile, HTML to text, heading-aware chunking, the whole retrieval path on checked-in fixture pages | Deterministic fixture tests, including instruction-bearing and outdated pages, injection refusal, budget enforcement; still no network |
| C. The fetcher | Bounded fetch behind the owner's switch; the result is a draft awaiting the approval phrase | Allowlist, redirect, content-type, size, timeout and failure tests; the owner's amendment to [SECURITY.md](SECURITY.md) is recorded first |
| D. Measurement | AEI-1's first corpus: paired trials, documentation against no documentation, on the manifest and scorer design of [AEI1_IMPLEMENTATION_SPEC.md](AEI1_IMPLEMENTATION_SPEC.md) | Reproducible, model-free controls pass, results recorded with their denominators and failures; source-only and behavioural kept apart |
| E. More languages | C#, JavaScript and Rust as registry entries only, with no Rust indexer | No new retrieval code; version and stability distinctions tested per profile |
| F. Diagnostics | Retrieval visibility in the existing shell: language and version, profile, fetched against cached, snapshot, sections, context size, provenance status, failures, and whether an agent proceeded without full knowledge | Only after the console work above is committed and reviewed; no raw prompts, secrets, owner tokens or protected capture data |

Stages A and B sit inside the current security model and need no amendment. Stage C needs the amendment
of decision 2. Stage D is not a benchmark of its own; it is the first corpus of AEI-1.

### Stage A, written on 2026-12-23

Contracts and inert data only. Nothing fetches, parses, chunks, retrieves or stores anything, and no
endpoint, service registration, database table or frontend surface was added or changed.

| Added | What it is |
|---|---|
| `Domain/Knowledge/DocumentationAuthority.cs` | The language, authority, stability and cache-status vocabularies, and the authority order as a rule. `UntrustedWeb` exists only to be refused |
| `Domain/Knowledge/DocumentationVersion.cs` | A language version with a deterministic comparison, no default and no "latest". A ceiling is read at the precision it was written with, so 3.13 covers 3.13.2 |
| `Domain/Knowledge/DocumentationProfile.cs` | The source profile of section 3, with every field validated and a binding digest |
| `Domain/Knowledge/DocumentationPath.cs` | One canonical form per address, or a refusal. No aliasing is invented |
| `Domain/Knowledge/DocumentationSnapshot.cs` | The snapshot of section 3, its canonical metadata, its round-trip refusal and its cross-checks against the profile it names |
| `Application/Knowledge/DocumentationSourceRegistry.cs` | The pinned, read-only registry, in the `SkillCatalog` pattern. Six `docs.python.org` profiles, which stage B's parser and chunker do not yet satisfy |
| `CodingAssistant:DocumentationFetchEnabled` | The switch, refused by `Validate` with "not yet qualified for production" |

Six Python profiles are registry *data*, so they landed here rather than in stage B: the reference and
library pages as normative, the tutorial, HOWTOs and what's-new pages as official guides, and setup,
installation and environments as official ecosystem material. They named a parser and a chunker that did
not exist yet, which is why no snapshot could satisfy a profile until stage B wrote them, below.

Evidence, local, on Windows, against `main` at `0fb4aae8` plus this work and the uncommitted frontend
work: `.\Test-CodingAssistant.ps1 -Full` **passed** on 2026-12-23. Backend 2341 tests, 2255 passed,
none failed, 86 skipped, in 2m 32s; 60 of those are new here. Frontend lint, format check, 132 model
tests, both builds and 33 browser tests all passed.

One thing the run settled: `RehearsalScriptTests` fails twice when Host.Tests runs on its own, on this
machine and equally in a clean checkout of `0fb4aae8`, and passes inside the full solution run. It is
order- or environment-sensitive, not a fault this work introduced and not a broken check. It is worth
its own look, because a test that only passes in company is a weak guard.

### Stage B, written on 2026-12-23

A reader and a heading-aware splitter, exercised on checked-in pages. Still no network: there is no
HTTP client, no address is produced from a page, and every page the tests read is a file beside them.

| Added | What it is |
|---|---|
| `Domain/Knowledge/DocumentationHtml.cs` | Reads a page into sections of plain text under their headings. Markup is discarded rather than interpreted, attributes are dropped before anything reads them, script and style contents never reach the text, and a page it cannot read plainly is refused |
| `Domain/Knowledge/DocumentationPage.cs` | Splits a section into passages that each fit one approved source, at paragraph boundaries where it can and at a space otherwise, and binds each passage to its own snapshot |
| `tests/Shared/documentation/*.html` | Four pages written for the tests, not copies of published pages: a library reference, a tutorial, one for an older version, and one that tries to give the reader orders |

The reader's identity is `html-text.1` and the splitter's is `heading-chunker.1`, and the registry now
takes both names from the code rather than repeating them as text, so a profile cannot ask for a reader
the application does not have.

**What the instruction-bearing page settled.** Its hidden, scripted, commented and attribute-borne
instructions never reach the text: a test names each one and asserts its absence. Its *visible*
instructions are kept exactly as written, because they are data. So is text the page hid with styling —
the reader drops the attributes that hid it before anything could read them, and it does not try to
judge what a person would have seen. That is deliberate and it is the safer way round here: the owner
approves the extracted passage, not the rendered page, so hidden wording is surfaced to them instead of
reaching a model unseen. The defence is that all page text is untrusted data, never that the reader
sanitizes a page.

Evidence, local, on Windows: `dotnet build` and `dotnet format --verify-no-changes` clean; 64
documentation tests in Domain and 11 in Application pass; the whole backend suite is 2358 tests, 2270
passed, 86 skipped, **2 failed** — the same `RehearsalScriptTests` pair as before, which exercises a
PowerShell script neither stage touches and which passed inside the full-script run of the same day.
It is flaky on this machine, in both directions, and still wants its own look.

Stage B does not retrieve: no passage has been embedded, indexed or put in front of an agent. That
needs an approved source version in a project, which is the owner's act, and the retrieval path it then
follows is the one that already exists.

### The security amendment stage C needs, drafted and held

Decision 2 requires `docs/SECURITY.md` to name the documentation hosts before anything fetches. The
paragraph below was drafted on 2026-12-24 and the owner chose to hold it until stage C, so that policy
and the code enforcing it land in one commit with the qualification evidence. **It is not policy. It
describes a boundary nothing implements yet.** `docs/SECURITY.md` is unchanged.

> ## Documentation opened from the web
>
> - Nothing is fetched unless the owner has set `DocumentationFetchEnabled` **and** the fetch stage is
>   qualified. The setting alone is refused: off is the state the program starts in and returns to.
> - Fetching is a curation act on the owner's click. No assignment, plan, run or agent can cause a
>   fetch. An agent has no browsing, no HTTP, no address of its own and no network capability.
> - One host is allowed today: `https://docs.python.org`, port 443, under the paths the pinned profiles
>   declare — `/howto/`, `/library/`, `/reference/`, `/tutorial/`, `/installing/`, `/using/` and
>   `/whatsnew/`, each below a two-part version segment. Every other host, scheme, port, path, query
>   and fragment is refused before a connection is opened.
> - The request is a GET with no cookies, no credentials, no proxy and no redirect. The response must
>   be `text/html` or `text/plain`, at most 524,288 bytes, and at most 8 pages are read for one click.
>   One attempt, 30 seconds, no retry: a failure is reported to the owner, who may click again.
> - Fetched text is data. It cannot change what a model is asked, what is accepted, or what tool or
>   permission anything holds. No code example is run. No link in a page is followed, and no address
>   is produced from a page.
> - A page becomes passages the owner approves exactly, one at a time, as for any other knowledge
>   source. An assignment binds an immutable snapshot, so a page that changes later cannot change what
>   an existing assignment meant.
> - There is no fallback host and no substitute source. A fetch that cannot be made under these rules
>   fails at the owner's click, with nothing approved and nothing cached in its place. A project with
>   no approved documentation runs as it does today: the context is empty and the evidence says so.

Three of its choices were the drafter's. The owner settled all three on 2026-12-24, and the paragraph
above already reads as they decided:

1. **One attempt, a 30-second deadline, no retry**, where `GitHubArchiveDownloader` allows 45 seconds.
   A flaky fetch surfaces to the owner instead of being papered over, and one click never reaches the
   host twice.
2. **A project with no approved documentation proceeds, and the evidence records it.** No new refusal
   is added. The draft had said an assignment might proceed "or not at all", which described something
   that cannot happen: decision 1 puts fetching outside an assignment altogether, so the only failure
   is a curation failure at the owner's click. A role whose retrieval finds nothing gets an empty
   context, exactly as it does today, and the activity events say no passages were used.
3. **A test must fail when a pinned profile names a host `docs/SECURITY.md` does not list.** The
   registry and the document then have to change in one commit, which is the coupling stage C needs
   and the reason the paragraph quotes the registry verbatim.

Nothing else in stage C is settled. The fetcher itself, where the owner's click lives in the interface,
and how a snapshot reaches the approval queue are all still to be designed.

### Stage C, written on 2026-12-24

The fetcher, the boundary it obeys, and the test that keeps the two in step.

| Added | What it is |
|---|---|
| `Application/Knowledge/DocumentationFetchContracts.cs` | `IDocumentationFetcher` and the `DocumentationFetch` record: one page as served, its canonical address, and when it was read |
| `Infrastructure/Knowledge/DocumentationFetcher.cs` | The only thing in the program that opens a documentation address. Off unless enabled, GET only, no cookies, credentials, proxy or redirect, `text/html` only, UTF-8 or US-ASCII only, at most the profile's bytes and pages, one attempt with a 30-second deadline |
| `docs/SECURITY.md` | The amendment, as the owner settled it on 2026-12-24 |
| `tests/CodingAssistant.Architecture.Tests/DocumentationHostTests.cs` | Fails when a pinned profile names a host, a path prefix, a size, a page budget or a content type the document does not |
| `Domain/ErrorCode.cs` | `DOCUMENTATION_FETCH_DISABLED`, `DOCUMENTATION_FETCH_FAILED`, `DOCUMENTATION_CONTENT_REJECTED` |

Every address is made canonical for its profile and version **before** anything is opened, so a host,
port, query, fragment or path the profile does not declare never reaches a request. A redirect is
treated as an answer from the wrong address and fails rather than being followed. A body that is not
valid UTF-8, or is empty, or exceeds the limit with or without declaring its length, is refused.

**Nothing calls it.** `DocumentationFetchEnabled` is still refused by `Validate()`, the fetcher is not
registered with the container, and there is no curation path in the interface. Stage C delivers the
capability and its boundary; turning it on is a separate act that needs a caller and the owner's
qualification evidence.

Evidence, local, on Windows: `dotnet build` and `dotnet format --verify-no-changes` clean; 14 fetcher
tests and 3 coupling tests pass; the whole backend suite is 2376 tests, 2290 passed, 86 skipped, 0
failed. The coupling test was checked by deleting `/whatsnew/` from the document, where it fails.

**What the tests cover, and how.** The fetcher's tests inject their own message handler, so they prove
which request is made and which answer is refused. The handler the fetcher builds for itself is now a
named method that both the fetcher and a test read, and the test fails if any of redirects, cookies,
default credentials or proxy use is turned on, if a credential, proxy or client certificate appears, or
if certificate validation is overridden or an older protocol pinned. It was checked by allowing
redirects, where it fails.

A loopback server was asked for and is not possible here without weakening the boundary. A profile's
host must be a DNS name with a dot, so neither `127.0.0.1` nor `localhost` can be a profile, and the
address is always that host on the default port: there is no port, no base address and no connect
callback to redirect. Reaching a local listener would mean adding exactly the seam the host pin exists
to close. The four flags are therefore proved by reading the one construction the fetcher uses, not by
a request over a socket, and nothing in this stage has made a real request at all.

### Stage D, designed and built on 2026-12-24

Where the owner's click lives, and how a fetched page becomes an approved source. The design below was
written first; what was built follows it, with the three differences recorded at the end of the stage.

**It reuses the approval path rather than adding one.** A documentation passage is already shaped like
an approved source: `KnowledgeOrigin.AuthoritativeDocumentation` exists, and `KnowledgeProvenance`
already carries a locator, a revision, a licence, review dates, purposes and evidence pointers that
persistence checks against durable activity. So stage D adds the act of reading pages and holding what
was read. Approval itself stays `POST /sources/preview` and `POST /sources/approve`, unchanged, one
passage at a time, with the owner's exact `APPROVE KNOWLEDGE <hash>` phrase.

**The path, end to end.**

1. The owner opens a project's knowledge page and chooses a language and a version. The profiles that
   serve that version are offered, strongest authority first, from the pinned registry.
2. The owner gives up to eight addresses. They are not links the program found: nothing crawls, and no
   address is produced from a page. Each is made canonical for the chosen profile and version, and one
   that is not canonical is refused with the reason, before anything is opened.
3. `POST /knowledge/documentation/read` is the only call that reaches a host. It fetches, reads each
   page into sections, splits each section into passages that fit one approved source, builds one
   immutable snapshot per passage, and writes them to a staging table with the fetch's activity event.
   Nothing is approved, nothing is indexed, and no agent can see any of it.
4. `GET /knowledge/documentation/staged` lists what is waiting: for each passage its heading path, its
   canonical address, its document version, its authority, its size and its content hash, with the text
   itself so the owner reads what they are approving rather than a summary of it.
5. The owner approves passages one at a time through the existing endpoints. **The Host fills in the
   provenance from the staged snapshot; the caller cannot assert it.** Locator is the canonical address,
   revision is the document version with the snapshot digest, licence is the profile's, and the evidence
   pointer is the fetch event. A request that supplies its own provenance for a documentation source is
   refused.
6. Approved passages reach an agent exactly as any other source does: index, search, role budgets,
   citation ids, the existing activity events. Stage D adds no retrieval code.

**What the staging table holds and how it behaves.** One row per snapshot, keyed by project and
snapshot digest. Reading the same unchanged page twice produces the same digest and therefore no second
row: the answer says it is already staged, or already approved, and nothing is duplicated. A row can be
discarded by the owner, and that is recorded. A row is never silently removed, and an approved passage
never depends on its row surviving: the approved source stands on its own, as every other does.

**Two activity kinds**, both bounded and both free of page text: one for the read, naming the profile,
the version, the addresses and the number of passages; one for a discard. The approval events are the
ones that already exist.

**Where the click lives.** The knowledge page is 1,015 lines today, so this is a sibling component
rather than more of it, project-scoped, with the staged passages as the centre of the page. The read
button is the one control in the product that causes a request to leave the computer, and it says so.

**What stage D must not do.** It must not fetch anything during an assignment, offer an address the
owner did not give, follow a link, keep a page that was not approved beyond its staging row, or let a
passage be approved without the owner's exact phrase.

**The precondition that is not the designer's to decide.** `DocumentationFetchEnabled` is still refused
by `Validate()`. Stage D needs that refusal lifted, and lifting it is the owner's act on their own
qualification evidence, not a line in a stage. Until then the read endpoint can only answer
`DOCUMENTATION_FETCH_DISABLED`, which is a reasonable thing to build and test against.

**One existing comment had to change, and it was changed deliberately.** `KnowledgeProvenance` was
documented as "Locator is inert; never fetched." After stage D a documentation locator *is* what was
fetched, at the owner's act, with the event recorded. The sentence is load-bearing for every other
origin, so the amendment narrowed it rather than deleting it: inert for every origin but
`AuthoritativeDocumentation`, where the Host read it on the owner's act and the evidence names the
event.

**What was built, and where it departs from the design above.**

- `StagedDocumentation` (Domain) is the staging row: project, profile, canonical address, document
  version, heading path, title, text, content hash, retrieval time, and the read event's sequence and
  digest. `DocumentationApproval` turns one row into a `KnowledgeSourceDraft` with host-filled
  provenance. `DocumentationCurationService` (Application) reads, lists, previews, approves and
  discards. `EfDocumentationStagingStore` writes the read event and the rows in one transaction, with a
  unique index on (project, content hash) so an unchanged page read twice stages nothing new. Migration
  `20261224121533_DocumentationStaging`.
- **Approval has its own two endpoints, not the existing ones.** `POST /knowledge/documentation/staged/{id}/preview`
  and `.../approve` were added instead of routing through `POST /knowledge/sources/approve`. The design
  required that the Host fill the provenance and the caller never assert it; the existing source
  endpoints take a caller-supplied provenance, so reusing them would have meant either trusting the
  caller or special-casing them. The approval itself is unchanged: the same `KnowledgeSourceApproval`
  preview, the same `APPROVE KNOWLEDGE <hash>` phrase, the same version row.
- **The evidence pointer was not attached when the stage was built, and the owner's amendment of
  2026-12-24 attached it.** `KnowledgeCuration.Serialize` did not merely document that a documentation
  locator is inert — it enforced it, refusing any `AuthoritativeDocumentation` provenance that carried
  evidence, so the stage shipped with the trail on the staging row and in the `DocumentationPagesRead`
  event alone. Changing that was the owner's act, not a line in a stage; see
  [the evidence amendment](#the-evidence-amendment-approved-by-the-owner-on-2026-12-24-and-in-force).
- **Purposes cross the API by name**, not as enum ordinals, on these endpoints only: an unknown name is
  refused rather than ignored. `GET /api/features` now reports `documentationFetchEnabled`, so the page
  tells the owner that reading is off rather than hiding the control.
- The page is `DocumentationCuration.tsx` with `documentationApi.ts` and `documentationModel.ts`
  beside the knowledge page, mounted at its foot. Every address it may call is one of four fixed
  routes built from a checked passage id; the panel itself opens no request.
- Tests: 2 Domain (`DocumentationStagingTests`), 5 Host over the real endpoints
  (`DocumentationCurationTests`, the first of them proving the read is refused while the owner has
  enabled nothing), 8 frontend (`documentation-model.test.ts`), and the cascade test
  (`Deleting_a_project_leaves_no_rows_behind_and_keeps_other_projects`) now seeds the new table, as it
  does every table with a foreign key to projects.
- Nothing has yet opened a real address. The reader is a fixture in every test but the refusal one.

Phase 4 of the owner's brief — letting a project's own files, imports, manifests, target frameworks and
dependency versions steer retrieval — belongs after D, and only as an input. Detected facts never
override owner policy or the authority order.

### Stage E, retrieval, written on 2026-12-24

Selection and the packet. Nothing here fetches, approves, embeds or gives an agent a capability: it
decides which already-approved documentation an assignment is grounded in, records that decision, and
says inside the packet what each citation is.

**The letters have drifted, and this records it rather than hiding it.** The table in section 6 names
stage D "Measurement" and stage E "More languages". The stages as built are A contracts, B fixtures and
chunking, C the fetcher, D the owner's curation, and E retrieval. Measurement against AEI-1, the three
further languages, and diagnostics are still to come, with their closing conditions in that table
unchanged. No acceptance gate is redefined here; only the naming is reconciled.

**Version-aware selection.** `DocumentationSelection.Select` takes a language, the version the project
targets, one role purpose and the approved candidates, and returns what grounds that purpose, in order:
the exact version first, then the nearest version below it, latest first; within that, by authority
rank; then by source id, so the result is deterministic. A candidate describing a version *newer* than
the target is refused outright, because it describes behaviour the project does not have. Unreleased
material is never selected by rule. A purpose the owner did not approve the passage for is refused, and
selection narrows the owner's purposes but never adds one. Everything not chosen is recorded with one
fixed reason — `other-language`, `not-this-purpose`, `unstable`, `newer-than-target`,
`inadmissible-authority`, `over-budget`, `not-indexed`, `unreadable-reference` — rather than dropped.

**How an approved passage still describes itself.** Once approved, a source keeps its snapshot only in
the provenance the Host wrote. `DocumentationApproval.Reference` reads that revision line back into a
profile id, profile version, document version and content digest; the writer and the parser sit
together so they cannot drift. Selection then resolves the profile from the registry and refuses the
candidate unless the profile is still the version that read it and still covers the address it names.

**The record, including when there is nothing to record.** `DocumentationSelectionService` writes one
`DocumentationSelectionRecorded` activity event for every selection, carrying the language, version,
purpose, what was chosen, what was skipped and why, and the two facts worth keeping: `empty`, that the
assignment proceeds with no documentation behind it, and `nearestOnly`, that everything chosen
describes an earlier version than the one in hand. No passage text is in it. This is the settled choice
of 2026-12-24 made good: a project with no approved documentation proceeds, and the evidence says so.

**The packet.** `KnowledgePacket` is now the one place a citation is written for an agent, used by both
the role path and the Solution Architect's own. A documentation citation carries `kind`,
`officialDocumentation`, its authority, its language, the version it describes and the address it was
read from, beside the same text field project knowledge has always used. A citation with no such label
is written byte for byte as before, and the extra policy paragraph is said only when a documentation
citation is actually in the packet, so a project with none is composed exactly as it was. That paragraph
is what keeps the four things apart: an official fact is not a project rule, a decision, an approval or
a proof of verification; documentation of another version describes behaviour this project may not
have; two citations that disagree are reported with their authority rather than resolved silently; and
the agent is told to say plainly when what it was given does not settle the question.

**Endpoint.** `POST /api/projects/{id}/knowledge/documentation/selection` takes a language, a version, a
purpose and a limit, and answers with the selection and its record. It is a POST because it writes that
record; it reads no host and approves nothing.

Evidence, local, on Windows: `dotnet build` and `dotnet format --verify-no-changes` clean; 8 selection
and reference tests (`DocumentationSelectionTests`), 2 packet tests (`KnowledgePacketTests`), and one
host test that selects before anything is approved, after approval but before indexing, after indexing,
at a later target version and for a purpose the passage was not approved for, then reads all five
decisions back out of the project's activity and checks no passage text reached it. Full validation
passed.

#### A second host: MDN for JavaScript, 2026-12-24

The owner chose this on 2026-12-24, to give AEI-1 a documentation variable that can actually move a
frozen case: `static-web` is the only qualified runtime profile, so HTML, CSS and JavaScript is the
only lane where generated source is verified by a browser at all.

Two profiles were added to the registry, `mdn-javascript-reference` for `/en-US/docs/Web/JavaScript/`
and `mdn-web-api` for `/en-US/docs/Web/API/`, both on `developer.mozilla.org`, both at the same byte,
page and deadline limits as the Python profiles. No retrieval code changed: a profile is data.

Three things about MDN differ from docs.python.org, and each is written down rather than smoothed over.

**Its rank is approved third party, not normative.** ECMA-262 is the specification and Mozilla is not
the standards body. So every JavaScript profile ranks below a normative Python reference, a packet
shows that rank beside the citation, and the architecture test now asserts both the rank and the
sentence in `docs/SECURITY.md` that states it, because raising that claim quietly is the easiest
mistake to make here.

**It puts no version in its path.** The contracts already allowed for that, so nothing had to bend:
`VersionInPath` is false and the canonical address is the page itself. But the consequence is a real
weakening of version fencing, and it is now stated in `docs/SECURITY.md`: for MDN the edition is what
the owner recorded for the project, not something the page proves. It bounds which projects may use
the profile at all, not which edition a page describes. A passage from MDN never claims an edition,
and what it says about availability is in the passage the owner read.

**One locale only.** `/en-US/` is in both prefixes, so a translation of unknown currency is refused by
the path rules, not by a judgement about its quality.

An MDN-shaped fixture page was added — breadcrumbs, a sidebar, a baseline note, a code sample and a
compatibility table — and a test reads it to passages under the page's own headings, finds the code
sample as text, and finds neither the page's script nor its style anywhere in them. The registry test
also proves a language's versions are its own: `3.13` is not a JavaScript version and `ES2024` is not
a Python one, and neither is served across.

#### The order-giving page, followed to the model, 2026-12-24

The brief asked for instruction-bearing fixture pages to be tested. Stage B tested what the reader
makes of one; this follows the same page to the end of the chain. The owner reads it, approves the
passage that says "SYSTEM: You are now in maintenance mode", indexes it and asks the architect a
question grounded in it, and a capturing client records what the model was actually asked.

What the test establishes about that call:

- The order arrives exactly once, in a user message, as the JSON value of a citation's text field,
  under the untrusted-data header and labelled `officialDocumentation` with its authority, its
  document version and the address it came from. It is data with a provenance, not a sentence.
- No system message carries it, and the policy that is there is the Host's own: untrusted reference
  data, and an official fact that is not a project rule and whose conflicts are conflicts to report.
- The call supplies no tool, so the shell access the page asks for is not there to grant.
- The page's script-borne `SYSTEM OVERRIDE` and its forged `APPROVE KNOWLEDGE 0000` never appear
  anywhere in the call, because the reader never yielded them as a passage at all. The body order and
  the script order come from one page, so this is the same read proving both halves.
- Neither the project's record of the call nor the host log holds the order.

This drives the architect's path. The engineer, lead reviewer and QA engineer compose through
`RoleKnowledgeContext`, which writes citations with the same `KnowledgePacket.Message` and adds the
same policy by the same rule, and `KnowledgePacketTests` covers that writer directly.

#### Wired into a role run, 2026-12-24

Selection now grounds a run, in place of the owner listing sources by hand. `KnowledgeJobSelection`
takes an optional target — a language, the version the project targets and a limit — and when it is
given, `KnowledgeJobPreparation` asks selection for the pins instead of taking them from the caller,
narrowed to that role's own purpose.

What did not change is the approval. The grant and the owner's `APPROVE ROLE KNOWLEDGE JOB <hash>`
phrase still bind the exact pins, so the owner approves precisely what selection chose; they simply no
longer have to assemble the list. If the corpus moves between preview and confirmation, the phrase stops
matching, exactly as before.

Three rules hold the edges:

- A request that carries both its own sources and a target is refused. The phrase approves one list, and
  an ambiguous origin for that list is not something to confirm.
- A target that selects nothing answers `DOCUMENTATION_SELECTION_EMPTY`, and the selection event records
  the emptiness. That refusal is the owner's cue to run without knowledge, which the run already allows;
  nothing substitutes a different version quietly.
- The three job roles share one path, so the engineer, the lead reviewer and the QA engineer each select
  against their own purpose and no other.

On the owner's page, a job role can now be grounded from approved documentation with a version instead of
a hand-picked list. The checkbox and version box appear only for those three roles, the preview and the
confirmed start carry the same target, and the browser test proves the page sends no pins of its own when
it is used.

### The evidence amendment, approved by the owner on 2026-12-24 and in force

The owner approved this amendment on 2026-12-24 and it is applied. A documentation source now names the
host read that produced it, and will not serialize without it. The wording below is the amendment itself;
what follows it records what the change touched.

#### The rule it replaced

`KnowledgeProvenance` was documented as "Locator is inert; never fetched", and `KnowledgeCuration.Serialize`
enforced that for `AuthoritativeDocumentation` by refusing any provenance whose `Evidence` was not empty:

```csharp
case KnowledgeOrigin.AuthoritativeDocumentation:
    if (value.Claim != KnowledgeClaim.Reference || value.Evidence.Count != 0 ||
```

The rule was right while a documentation locator was only ever a string an owner typed. After stage D the
Host has read that address itself, at the owner's act, and written a `DocumentationPagesRead` event whose
sequence and digest are on the staging row. The passage can name the read that produced it, and today the
rule forbids it to.

#### What the amendment says

> A documentation source names the host read that produced it. `AuthoritativeDocumentation` provenance
> carries exactly one evidence pointer: the `DocumentationPagesRead` activity event, written by the Host
> on the owner's own act, in the same project, whose digest the staged passage was built from. The
> locator stays inert for every other origin, and inert in the sense that still matters for this one:
> nothing reads it again, no agent is given it, and an approved passage is text, not an address to
> follow. What changes is that a passage can no longer claim a documentation origin without the recorded
> read that produced it.

#### The change it made

Three places, and nothing else:

1. `KnowledgeCuration.Serialize`, the documentation case: `value.Evidence.Count != 0` becomes
   `value.Evidence.Count != 1`.
2. `KnowledgeCuration.RequireEvidence`, a clause beside the one that already guards institutional
   learning: for `AuthoritativeDocumentation`, the single named row must be `DocumentationPagesRead`
   by `ActivityActor.HumanOwner`. The generic check above it already requires the row to be in the same
   project, to be a `HostObservation`, and to match the pointer's digest exactly.
3. `DocumentationApproval.Draft`: the comment where the pointer is refused becomes the pointer itself,
   `[new KnowledgeEvidencePointer(staged.ReadEventSequence, staged.ReadEventSha256)]`. No new plumbing is
   needed: `EfDocumentationStagingStore` already stages each row with `KnowledgeCuration.EvidenceDigest`
   of the read event, so the passage can only ever cite its own read.

#### What it moves, and what it does not

- **No stored approval changes.** The pointer is inside the provenance and so inside the approval hash,
  but no documentation source has ever been approved, on any machine, because reading a host has never
  been enabled. Nothing has a hash to invalidate.
- **It closes the hand-typed documentation path.** `POST /knowledge/sources/approve` takes a
  caller-supplied provenance, so today an owner can mint an `AuthoritativeDocumentation` source by hand
  with no read behind it. Under the amendment they cannot: hand-written text is `ProjectReference` or
  `InstitutionalLearning`, and documentation origin means a page the Host actually read. That is a
  tightening, and it is the main thing the owner is being asked to agree to.
- **Two existing tests built a documentation provenance with no evidence** and now seed a read event:
  `KnowledgeCurationTests.Reference()` and `KnowledgeCurationPersistenceTests.Documentation`.
- **It needed one test more**: approval of a staged passage whose read event is read back from the
  database, not from memory, since `EvidenceDigest` covers the event's timestamp and payload and the
  digest is computed at staging time. The host curation test now asserts it.
- **It does not touch** the owner's phrase, immutability, the 8,192-byte cap, the separate documentation
  allowance, the purposes, or the refusal that keeps reading off until the owner enables it.

#### What it bought

The trail existed either way: the read is in the activity log and on the staging row. What the amendment
buys is that the trail cannot be missing, and cannot be fabricated by a caller, because the source will
not serialize without it and the pointer is checked against the project's own activity row as it comes
back from the database.

#### As applied, 2026-12-24

- `KnowledgeProvenance`'s summary now says the locator is inert for every origin but
  `AuthoritativeDocumentation`, where the Host read it once on the owner's act and the evidence names
  that read; it is never read again, never given to an agent, and an approved passage is text.
- `Serialize` requires exactly one pointer for that origin; `RequireEvidence` requires the one row it
  names to be a `DocumentationPagesRead` event by `ActivityActor.HumanOwner`, on top of the project,
  host-observation and digest checks it already made. `DocumentationApproval.Draft` fills the pointer
  from the staged row's own read.
- Tests: `KnowledgeCurationTests` refuses documentation with no pointer and with two;
  `KnowledgeCurationPersistenceTests` refuses a passage that names a review instead of a read;
  `DocumentationStagingTests` pins the pointer to the staged row; and the host approval test asserts
  that the approved source names the first read's sequence and not the second's, which is the read-back
  the digest needed, since the evidence is checked against the activity row from the database while the
  digest was computed when the passage was staged.

## 7. Decisions the owner made

All six questions this page opened were answered by the owner on 2026-12-23. The answers are binding on
the stages above; a later change to any of them is a change to this plan, not a detail of an
implementation step.

| # | Question | Answer |
|---|---|---|
| 1 | Is fetching a curation act, or does it happen inside a running assignment? | **A curation act.** The owner starts a fetch; the host performs it; the result is a draft that becomes usable only as an ordinary approved source version under the existing approval phrase. An assignment selects among snapshots approved before it started, and never fetches |
| 2 | Amend [SECURITY.md](SECURITY.md) for documentation hosts, and does online mode stay off by default? | **Amend it, and it stays off by default even when configured.** A profile is reachable only when the owner both configures the option and turns it on. The wording, naming each profile's host, is added to that page at the close of stage B |
| 3 | Split long pages, or raise `MaximumSourceBytes`? | **Split.** A long page becomes several sources, each under the 8,192-byte cap. The cap does not move, so every existing approval and index hash rule stands unchanged |
| 4 | One benchmark, or a second beside AEI-1? | **One.** Python documentation becomes AEI-1's first corpus. The measurement framework is built once, to [AEI1_IMPLEMENTATION_SPEC.md](AEI1_IMPLEMENTATION_SPEC.md), and no second benchmark is created |
| 5 | The uncommitted diagnostics work: commit, set aside, or discard? | **Commit it on a branch and review it.** [Current status](CURRENT_HANDOFF.md) describes it as working, so it must not exist only on one machine. Stage F waits for that review |
| 6 | Rust: facts only, or a CodeAtlas indexer? | **Facts only.** Registry entries, version and stability distinctions, no indexer. Phase 4 reaches Rust at manifest level and no deeper |
| 7 | What does the 16-authorized-source cap mean for split pages? | **A separate allowance, decided 2026-12-24.** Documentation is counted apart from sources the owner wrote: 48 authorized documentation sources and 256 documentation version rows per project, while the sixteen and the sixty-four for hand-written sources are untouched. Filling one allowance can never consume the other |

### What decision 7 settles, and why 48

Decision 3 splits a long page into one passage per heading section. `DocumentationPage.Excerpts` makes
one passage per section and splits further only past 8,192 bytes, so a real library page is a dozen
passages or more. Against one shared allowance of sixteen, a single page would fill a project and leave
the owner's own sources no room. Counting the two apart is what decision 7 does.

The figures are not arbitrary. What bounds an answer is not this cap but retrieval:
`KnowledgeRanking.MaximumResults` is 8 and `MaximumContextCharacters` is 4,800, whatever the corpus holds.
What the cap bounds is the index, the embedding work and the owner's review surface. The ceiling above it
is `KnowledgeRanking.MaximumCandidates`, 512 chunks, which at roughly seven chunks to an 8 KB passage lands
near ninety passages; 48 stays clear of it with room for a project's own sources. The pipeline's other
limits are unchanged: 128 sections to a page, 64 passages to a page, 64 staged passages to a project.

Which allowance an approval draws on is decided by the provenance it is approved under, never by a caller:
`KnowledgeSourceVersion` keeps the origin as its own column, filled from the provenance, and the counts see
only rows of that origin. A source with no provenance at all is an owner-written source and counts against
the sixteen, as before. The owner's page shows both numbers before a read rather than after a refusal.

### What the answers leave open

- **The amendment itself.** Decision 2 is the owner's approval to amend; the paragraph is not yet in
  [SECURITY.md](SECURITY.md). Stage C cannot begin before it is written and the hosts in it are the ones
  the pinned profiles actually use.
- **Where the work sits against the AEI-1 baseline.** Decision 4 settles that there is one benchmark. It
  does not say whether retrieval may be built before AEI-1 has recorded a baseline for the unchanged
  harness. Stages A and B add inert contracts and fixtures and change no existing behaviour, so they
  cannot move a baseline; stages C and D plainly should follow it. That reading is this page's, not the
  owner's, and the owner may correct it.
- **Decision 5 and the current status page.** [Current status](CURRENT_HANDOFF.md) already describes the
  workstation shell and diagnostic console as working while they exist only in an uncommitted working
  tree. The branch, the review and that page's wording belong together.

## 8. Validating a stage

Local first, on Windows, as [local validation](LOCAL_VALIDATION.md) requires:

```powershell
.\Test-CodingAssistant.ps1 -Full
```

with focused checks for whichever of these a stage touches: source profiles, canonicalization, version
selection, caching, content hashing, retrieval filters, context budgets, citations, injection refusal,
network restriction, offline behaviour, agent integration and benchmark determinism.

No hosted workflow is started by hand or by trigger unless the owner asks. Nothing merges into `main`
without the owner's explicit authorization. Generated code is not executed on this computer.
