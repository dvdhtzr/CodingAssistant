# CodingAssistant — AEI living progress tracker

**Roadmap:** [AEI_ROADMAP.md](AEI_ROADMAP.md), v1.0, owner-approved direction, 2026-12-15.  
**Status:** AEI-0 is closed. AEI-1's owner-local qualification and all 42 authorized actual-model trial
slots have completed in 21 complete pairs. The baseline marker is not yet earned because the report still
needs complete effort figures, independent recomputation and a locked target. Production execution remains
disabled.

**Model rebaseline:** At the owner's direction, the unrun revision-2 cohort was retired before any
trial consumed it. Revision 3 now pins the Software Engineer trial model to installed local
`qwen3-coder:30b` at digest
`06c1097efce0431c2045fe7b2e5108366e43bee1b4603a7aded8f21689e90bca`. The revision-2 authorization is
not valid for this cohort; a fresh exact authorization is required. The owner-local role roster now accepts six role-specific model
settings, with the existing grouped settings retained as fallbacks.

The exact phrase for the new cohort, authorized on 2026-12-29 before the host readback, was:

`APPROVE BENCHMARK TRIALS 0f54129e537117b6153ec937ec52cd1f073cf0e16290c3d3fcea2706c7a26dc2`

Owner-local qualification now passes for `qwen3-coder:30b`: the isolated Native probe against Ollama
0.40.26 produced two native Atlas consultations, two native completions, two source writes, two source
proofs and complete protected readback, with execution disabled. The earlier probe was invalid as a
qualification because its instruction did not require the native lookup; the qualification fixture now
requires that exact call. The follow-up `qwen3:30b` probe remains rejected and is not the selected model.
The authorized run used only `qwen3-coder:30b`; no other model consumed a benchmark slot. The sanitized
run record is [AEI1_TRIALS_2026-12-28.json](qualification/AEI1_TRIALS_2026-12-28.json).

## AEI-1 — started on 2026-12-24

**Marker:** not earned. `AEI1_BENCHMARK_BASELINE_PASS` is a rule in code and currently refuses because
tokens/repair attempts are unavailable for some trials, no independent recomputation exists and no target
is locked against this report. The 42 authorized trials themselves completed: 21 pairs, zero not-run slots.

Until 2026-12-25 it refused on two, the second being the transfer case L1's criteria, which had no
accepted evaluator. That was not a thing trials could fix: the rule reads every criterion of every case
in the cohort, so while L1 sat in it the marker could not be earned however well the trials went. The
owner settled it on 2026-12-25 by taking L1 out of the cohort, which is revision 2. See
[the cohort's own note](../benchmarks/aei1/README.md); L1's sealed expectations stay frozen, unjudged
and held for AEI-7.

| Package | State |
|---|---|
| AEI-1.1 — manifest, scorer, evidence bindings, model-free controls | Built on 2026-12-24 |
| AEI-1.2 — versioned fixtures and sealed expectations | Built on 2026-12-24, in JavaScript |
| AEI-1.3 — paired cohort plan and effort accounting | Built on 2026-12-24 |
| AEI-1.4 — owner-host preflight and actual baseline trials | Complete for Revision 3 on 2026-12-29: 42/42 slots, 21/21 pairs |
| AEI-1.5 — baseline report and preregistration | Report exists; independent recomputation, complete effort figures and target lock remain |

### What AEI-1.1 is

Three records and one scorer, in `src/CodingAssistant.Domain/Benchmark`, with no inference, no network
and no new runtime path:

- `BenchmarkCohort` freezes which cases are in the cohort, their publicly stated criteria, the arms it
  may be run in, the pinned model digest, the repeat count and the inference and elapsed ceilings. Its
  `Digest()` covers every one of those, with canonical ordering, so the same cohort written in another
  order is the same cohort and a cohort that says anything different is a different one.
- `BenchmarkRun` is one trial: case, arm, repeat, order, model digest, artifact, project and the effort
  it actually spent. An arm the cohort did not declare is refused, because a trial in an undeclared arm
  can be paired with nothing.
- `BenchmarkEvidence` is one trusted criterion result, bound to the case, the criterion, the cohort
  digest and revision, the artifact, the project, the evaluator and its version, the verification tier
  and an admitted job's receipt.
- `BenchmarkScoring` is the only thing that may say pass. A mandatory criterion passes only on exactly
  one current, applicable, qualified result that passed.

### The arms, and the documentation variable

The declared arms are the charter's A, B and C, plus the pair this milestone was asked for:
`DocumentationGrounded` and `DocumentationSuppressed` — the same harness, the same model digest and the
same budget, with the owner's approved documentation available or withheld. Because the arm is part of
the run and the run is checked against the cohort, the variable is locked by construction: a trial
cannot quietly be run in an arm the cohort never declared, and a pair cannot be assembled across arms
that were not both frozen.

### What AEI-1.2 is

The cohort is frozen, in `benchmarks/aei1`, in JavaScript against the static-web profile, because that
is the only runtime profile the owner's host has qualified and MDN is now pinned for it. Revision 2 is
seven cases in three families: two applications built from nothing, three changes to a frozen
application, and two reviews. Revision 1 had an eighth, the transfer case L1, taken out on 2026-12-25.

- `cohort.json` is what may be shown. It holds each case's family, title, criteria, verification tier
  and the digests — of its sealed expectations, and of the starting artifact where it has one. There is
  no field in it that could carry an answer, which a test asserts by case.
- `expectations/<case>.json` is what may not. Each one states, at the top, that it must never be placed
  in a prompt, a packet, a skill or any other input to a model, and each names at least one control: a
  known-good application that must pass, a known-bad one that must fail, a boundary the change may not
  cross, or spoofed evidence that must be rejected.
- `fixtures/notes-*` are the three frozen applications. They share a page and a stylesheet and differ
  only in their script: the base, one with a seeded off-by-one in the total, and one whose storage
  failure points at the reader while the writer is at fault.

Two bindings make the freeze mean something. `BenchmarkCohortFile.Read` accepts the manifest only as it
was reviewed — an unknown property, a duplicate property, a comment, a trailing comma, an arm or a tier
written as a number, or a schema version other than 1 is refused, not guessed. And a case's digests are
checked against the bytes on disk, over a canonical form with line endings normalized, so the same
digest holds on a CRLF checkout.

The application cannot reach the answers. `BenchmarkCohortFile` is given text and nothing else: it has
no path, no file access and no directory access, and a test asserts both that it contains none of them
and that no file under `src/` holds a path into `benchmarks/` or an expectations folder.

### What is judged, and what is honestly blocked

Each criterion names the one independent evaluator whose result counts for it. Eighteen of the twenty
five name one of the three the static-web profile qualifies: the Chromium lane, the script-syntax check
and the linked-asset check. Five name the structured review evaluator, added on 2026-12-24 and
described below. Since revision 2 none name none. The scorer's handling of an unjudged criterion is
unchanged and still tested: such a criterion scores `Blocked` and never passes, and where it is a
protected one the case fails closed instead of blocking.

L1's expectations stay frozen in `benchmarks/aei1/expectations`, unjudged and out of the cohort. Lesson
retrieval is AEI-7 and later; they were frozen before AEI-1 ran so the unseen variant is not written to
suit whatever AEI-1 turns out to show.

### The review evaluator, 2026-12-24

The review and diagnosis criteria were blocked because judging a written review means reading it, and
the only reader available is a model — a model's opinion of another model's review is not trusted
evidence. The way out was to change what a review submits, not to find a judge.

A review case now takes a bounded structure: findings, each a symbol in a file, and verdicts, each a
claim placed as supported, contradicted or unresolved with the digest of the artifact it was read from.
There is no prose field in the submission at all. `BenchmarkReviewEvaluator` compares that structure to
the rules sealed with the case, runs no inference, and returns an outcome with one of three fixed
sentences — never a file, a symbol, a verdict or anything else the case holds back, so a result can be
shown to the agent it judged.

Five rules, five criteria:

- **findings-include** — every place the case knows about is named. Reporting nothing, or reporting
  somewhere else, fails.
- **findings-within-artifact** — nothing is asserted about code the artifact does not contain. A file
  that is not there, or a symbol that is not in the file it names, is an invention.
- **verdicts-match** — every claim is answered, and placed where the case places it. Two of three right
  is wrong.
- **support-cites-artifact** — support cites the frozen artifact's digest. Another digest, or none, is
  spoofed evidence and leaves the claim unsupported.
- **names-symbols** — the cause is named, and naming only the place the symptom was printed is not
  naming it.

Each is exercised by a submission that passes and submissions that do not, against the real frozen
cases, because a judge that has only ever said yes has not been tested.

### Review transport and verification hardening, 2026-12-25

ProjectReview now uses the 16,384-token Ollama context group with its dedicated prediction budget.
Owner claim material is split into deterministic bounded messages: no message exceeds 18,000
characters, the claim material is capped at 58,000 characters and at most 35 messages are sent.
Oversized claim text is truncated before transport rather than producing an oversized request.

Verification evidence now records only the containment checks observed in the actual guest receipt.
The ten required security cases are complete and exact; missing, partial, duplicate-substituted or
unknown cases are not evidence. Generated execution remains closed. A durable one-use authorization
ledger binds spending to the exact subject and attempt, and a receipt from another attempt cannot
consume or satisfy that approval.

What no evaluator here judges is L1. Judging whether a mechanism was named on an unseen variant means
reading free text, and a substring match dressed as a transfer measure would be worse than no measure.
That is still the position, and since 2026-12-25 it is expressed by L1 being out of the cohort rather
than sitting in it as a criterion nothing can judge.

### The two figures, counted, 2026-12-24

The gate asks for medians of time, tokens and repairs. Time was counted; the other two were named as
unavailable. Neither was actually missing from the host — only from the benchmark.

Tokens are what the provider already reports for each round, `prompt_eval_count` and `eval_count`,
which the qualified round capture writes. Repair attempts are the attempts ancestral to a run, which
the review evidence reader already returns. So nothing new measures anything: a trial carries what the
host recorded, and an architecture test fails here if either record loses the field a report would
claim.

Three rules hold the figures honest:

- **Absent is not zero.** Every one is nullable on a trial. A trial the host did not record a figure
  for has no figure, and a repair count of zero means it was read and was none.
- **A total over rounds that did not all report is not a total.** One silent round makes the trial's
  token total absent rather than a sum of the rest, one silent trial makes the arm's total absent, and
  the other arm still reports its own. Each figure stands or falls on its own.
- **Declared ceilings.** The cohort now declares a token ceiling of 600,000 and a repair-attempt ceiling
  of 3 per trial, and a trial past either is a protocol error rather than an expensive result.

The marker reads availability from the data, so `Unmeasured` now fires only when a trial really did not
record something. A complete, reproduced, preregistered baseline with every figure recorded earns
`AEI1_BENCHMARK_BASELINE_PASS` — a test asserts that, because a rule that cannot be satisfied is not a
standard, it is a wall.

Against the repository as it stands the marker returns the remaining report/reproduction/target refusals;
it no longer returns the no-trials or no-preflight refusal.

### What AEI-1.3 is

A plan and a readback, both data. `BenchmarkPlan` is the frozen running order: forty-two trials, the
seven cases three times in each of the two arms. The two trials of a pair sit next to each other, so
warm and cold conditions are as alike as they can be, and which arm leads alternates by a rule fixed in
the plan's seed rather than by whoever starts the run. Deriving the plan again from the same cohort and
parameters gives the same order; a different seed gives the same work in another order, which a test
asserts both ways.

One parameter set governs the whole plan, so the arms cannot differ in temperature, top-p, context size
or sampling seed — there is nowhere in the record to put a second one. Temperature and top-p are held in
thousandths so a digest cannot depend on how a float was printed. A plan that does not reset the project
between trials is refused outright: without the reset, the second arm of a pair inherits what the first
one left behind.

`BenchmarkPairing.Rollup` judges nothing itself. Every outcome in it comes from the AEI-1.1 scorer; this
decides only which trial belongs in which slot, and refuses the ones that belong in none:

- a run at an order the plan does not have,
- two runs claiming one slot, which void that slot rather than being resolved in anybody's favour,
- a project used for more than one trial, which voids both, because a reset that cannot be shown did
  not happen as far as the readback is concerned,
- a run bound to another cohort digest or revision.

Every slot appears whether or not a trial reached it: a pair whose other half never ran is reported
incomplete and stays in the denominator. The paired difference is stated in percentage points over the
complete pairs alone, and it is `null` — not zero, not a number — when there are none, or when an arm is
not in the plan. The effort ledger is counts and seconds per arm, so a difference in outcome is read
beside what it cost rather than apart from it. A timeout stays a timeout: it is in its arm's totals, its
pair is complete, and it is not counted as a disagreement about quality.

The readback carries identifiers, counts and fixed reason strings and nothing a run produced, proved by
rolling up a cohort whose titles and criteria hold a planted answer and looking for it in the result.
An architecture test holds the whole Benchmark module to no `async`, no `Task`, no `HttpClient`, no
process, thread or timer, no database context, no clock and no randomness: there is no second scheduler
here because there is no scheduler here at all.

### What the plan cannot freeze yet

`benchmarks/aei1/plan.json` freezes the running order, the seeds and the parameter set. It does not
freeze the plan's own digest, and the file says why: a plan's identity includes the runtime digest, a
runtime or model change invalidates the pairing, and the host's runtime is not read until the AEI-1.4
preflight. The order does not depend on it, so the order is frozen now and tested against the rules;
the digest is the preflight's to record.

### What AEI-1.4's preflight is

A readback and a decision, and no more than that. `BenchmarkHost` is what the Host read: the .NET, Node
and Ollama versions, the processor, logical cores, memory, whether a GPU is present, and the digest of
the model as installed. Nothing in the module reads a machine, asks a provider or starts anything — the
Host supplies the values, and a field nobody read is empty rather than guessed, which the record
refuses.

`BenchmarkPreflight.RuntimeDigest()` is the value AEI-1.3 left open. A plan's identity includes its
runtime, and no host had been read, so `plan.json` froze the order and not the plan digest. This is the
reading: one digest over the versions, the hardware and the installed model. A different Ollama build
is a different runtime, so the same running order under it is a different plan — which is what the
charter means when it says a runtime change invalidates the pairing.

`Readiness` decides one thing, whether trials may begin, and it decides it only by refusing. Each of
these blocks by name:

- the installed model is not the one the cohort pinned,
- the preflight is for another cohort digest, revision or running order,
- a cap recorded at run time is not the one the cohort declared,
- the round capture is not qualified, so tokens could not be recorded,
- generated application execution is enabled,
- the holdout has already been revealed,
- the host readback is incomplete,
- a preflight for a stand-in is being used to authorize trials on the model,
- no owner authorization names this cohort, order and model.

### The phrase, and what it is for

A preflight authorizes nothing. Every check passing is not permission; the owner's phrase is, and
nothing in the code can produce it. The authorization is a record over an exact cohort, an exact running
order and an exact model, confirmed by:

```
APPROVE BENCHMARK TRIALS 0f54129e537117b6153ec937ec52cd1f073cf0e16290c3d3fcea2706c7a26dc2
```

That digest is revision 3's. Revision 2's phrase ended `c2803dec…` and authorizes nothing now: changing
the pinned model changed the digest, which is exactly what re-freezing is supposed to do to an authorization
written against the old one. Revision 1's phrase ended `1cc9832c…` and authorizes nothing as well. A test
reads the current cohort digest from disk, so if the cohort is re-frozen again this page fails rather than
leaving a line that would authorize nothing.

An authorization for another cohort, another order or another model authorizes nothing here, and one
granted after the host was read is refused: `BenchmarkPreflight` requires `GrantedUtc <= ReadUtc`, so the
authorization has to exist before the readback that reports on it, not be written to fit what it found.

The marker follows. A report on the pinned model now also needs a preflight that allowed its trials, so
a clean baseline from trials nobody authorized earns nothing. That is one more refusal in a rule that is
already mostly refusals.

### The gathering, 2026-12-24

`BenchmarkHostService` reads this host from what the application could already see, and it starts no
program, opens no address of its own and installs nothing:

- the .NET version, from its own runtime, in its own process;
- the local Ollama server's version, through `ILocalOllamaVersion`, which the model catalog already
  implements over the loopback address it already uses;
- the installed digest of the pinned model, through `IModelCatalog.DigestAsync`, which answers the rest
  of the application the same way;
- logical cores and available memory, from this process's own view of the machine.

Two values it cannot see that way, and says so rather than inventing: the **Node version** and whether a
**GPU is present**. Observing either needs a started program or a vendor tool. They come from what the
owner states, and where the owner has stated nothing the value is reported unread — which is what makes
`Readiness` block with `the host readback is incomplete`. The processor's name is read from the platform
where it exposes one and stated otherwise, and an observation is never overwritten by a statement.

So the gathering is honest about its provenance: most of the host is observed, two fields are the
owner's word, and nothing is a default. A composed preflight takes its caps from the cohort, so it
cannot record a wider cap than the cohort declared — and `Readiness` checks them anyway, because a
preflight can arrive from somewhere other than this composer.

### What AEI-1.4 now has

The owner authorized the exact cohort and the harness completed all forty-two slots in frozen order. The
private resumable ledger contains six runs for each of the seven cases, with no blocked or omitted slot.
The sanitized report records `generatedSourceExecuted: false` and `executionEnabled: false`.

### What AEI-1.5's shape is

The report now exists from the actual-model ledger. AEI-1.5 still needs a second independent composition
of the same readback, complete effort measurement, and a preregistered target bound to this report.

`BenchmarkReport.Compose` recomputes every outcome through the trusted scorer rather than taking one
from a caller, so a report cannot state a result the scorer would not. Beneath the paired readback it
puts the failure categories, in the scorer's own words with counts of criteria and of trials, and each
arm's medians — medians, not averages, each saying how many trials it was taken over. Inference calls,
not tokens: this harness counts calls, and a median labelled tokens would be a figure nobody measured.

What it cannot state is in the report rather than missing from it. `UnavailableFigures` is read from the
trials, not declared: a figure every trial recorded is measured, and one any trial left out is not.

A reproduction is a second composition of the same trials that agrees on the readback's digest. The same
trials called model-free is not a reproduction of a model run; one trial's evidence turned round is not
the same result. Both are tested as refusals.

A target is locked against one baseline report's digest and no other, at or above the charter's floor —
twenty percentage points, or thirty percent relative — with the holdout untouched and a moment attached.
Once locked, the figure cannot change and the threshold cannot be lowered. Raising it later is allowed,
because that makes the target harder rather than the result easier.

### What the marker refuses today

`AEI1_BENCHMARK_BASELINE_PASS` is a rule in code now, and it is a list of refusals: a baseline that is
not from the pinned model on the owner's host, a pair that never completed, a run the readback refused,
a criterion with no accepted evaluator, a figure the harness does not measure, a result nobody
recomputed, or a target not locked against that very report. Each keeps the marker unearned and each is
named in the answer.

Evaluated against the repository as it stands, it returns the three remaining refusals recorded in the
sanitized report: incomplete effort figures, no independent recomputation and no locked target. The
trial runner's successful preflight is now included in the marker evaluation. No generated application
execution was enabled by the runner.

### The controls that are in force

Eighteen model-free controls pass, and each is a way the scorer could have been talked into a pass:

- One good control passes, so the scorer is not merely refusing everything.
- One failed mandatory criterion fails the trial, however well the rest went.
- A protected criterion that did not pass fails the trial even when it was blocked rather than failed.
- Evidence that is missing, duplicated, bound to another cohort revision or digest, to another artifact
  or another project, from an unqualified evaluator, carrying a forged receipt, or offering source
  review where the criterion requires behaviour: each blocks its criterion and none passes.
- A timeout or a protocol error stays itself, with complete passing evidence present, and is not
  recorded as a failure; a trial over a declared ceiling becomes a protocol error.
- A cohort that is not well formed is refused rather than repaired, including a case with nothing
  mandatory in it, which could never fail and so would measure nothing.
- The answers are not in the manifest: a case carries the digest of its sealed expectations and nothing
  that could leak one, proved by serializing everything an agent could be shown and looking for them.

### The decision AEI-1.2 waited on, and how it was settled

The documentation corpus was Python and the benchmark cases could not be. `static-web` is the only
qualified runtime profile and covers HTML, CSS and JavaScript; `node-server` is unqualified; the C#
profile is a narrow pinned pilot. So documentation grounding could not have changed the outcome of a
single frozen case: the variable was locked, and on that cohort it was also inert.

The owner chose, on 2026-12-24, to pin MDN for JavaScript as an approved third party, with the
`docs/SECURITY.md` amendment that a second host needs. The frozen cohort is JavaScript on that account,
and the documentation arms can now separate a case that turns on which edition a method arrived in.

What is still not shown, and will not be until AEI-1.4, is that they do separate one. Freezing cases
whose answers hinge on version-specific behaviour is a design intent; whether grounding changes a real
model's output on them is the measurement, and it has not been taken.

## AEI-0 — closed on 2026-12-23

**Marker:** `AEI0_BASELINE_AND_MAPPING_PASS`

| Item | Value |
|---|---|
| Baseline | `main` at `9bccfa59a061ea895a2b57894390780cb1096348`, tree `4e0aa171f634046cc849e678e27b8406fb8ca7d9` |
| Evidence | [Windows acceptance record](WINDOWS_ACCEPTANCE_RECORD.md): all four parts passed on 2026-12-23, with its weak points listed at the end |
| Regression floor | Full local validation on Windows: 2131 backend tests, none failed, 74 skipped |
| Owner approvals | Benchmark charter, capability mapping and architecture contract, 2026-12-15; merge of this close, 2026-12-23 |
| Execution | Closed. No profile is executable, and the second stop is in place: [requirements](EXECUTION_PROMOTION_REQUIREMENTS.md) |
| Toolchain | .NET SDK 10.0.405, Node 26.13.0, Ollama 0.40.25, on Windows |

| Default role | Model | Digest |
|---|---|---|
| Lead, planning | `qwen3.5:9b` | `56671c2ab9385f9cfcb404638e32cd62d88e3501d44822208363c010179a3c90` |
| Software Engineer | `qwen2.5-coder:14b` | `9ec8897f747e246e970bc5cfdda85d22f1123dc2e3d34978a010a75968716849` |
| QA, as used in the acceptance | `qwen3.6:35b-a3b` | `a7eb95c53bcf96b4bdd008d0fab4a5dac88047d9c1a7a9ab88ed453423fbd87c` |

**Mapping.** The capability matrix is in the [architecture contract](AEI_ARCHITECTURE_CONTRACT.md). It was written against the
older commit `17f14ab6`, which is part of the baseline. On 2026-12-23, 28 source and test files that this tracker or the AEI-1
specification names were looked up by name in the baseline. All exist. `CausalReviewerBenchmark.cs` is now in
`src/CodingAssistant.Investigation` and `D12CausalBenchmarkTests.cs` in `tests/CodingAssistant.Campaigns.Tests`. Their contents were not
reviewed again, so AEI-1 has to read each file before it builds on it.

**Discrepancies, and how they were settled**

- The source safeguards of pull request 339 (`34b3a391`) are part of the baseline.
- The EF6, QA and EF7 candidates of December 2026 (`62c7a10f`, `3d4adc74` and `11d326d7`) are **not** part of it. They were never merged,
  and no owner acceptance of them is recorded. `main` took another path, through pull request 340 and the later redesigns. Work that
  exists only there, such as the guided triage page, is not a capability of the baseline.
- Two acceptance steps from older plans stay open and are not claimed here: AET-11 and the EF6 hands-on review. AEI-9 must take them up
  before it changes the Engineering Floor.

The dated checkpoints AEI-0.1 to AEI-0.6 are in the
[earlier version of this page](https://github.com/dvdhtzr/CodingAssistant/blob/9bccfa59a061ea895a2b57894390780cb1096348/docs/AEI_PROGRESS.md).

**Next action:** AEI-1.5 of the [AEI-1 specification](AEI1_IMPLEMENTATION_SPEC.md): independently recompute
the sanitized baseline, close the effort-capture gap or record it as unavailable, and preregister the
owner-approved target. AEI-2 remains blocked until the AEI-1 marker is earned.

## Milestone status

| ID | Name | Status |
|---|---|---|
| AEI-0 | Baseline and architectural audit | CLOSED on 2026-12-23 — `AEI0_BASELINE_AND_MAPPING_PASS` for `9bccfa59` |
| AEI-1 | Benchmark framework | TRIALS COMPLETE — 42/42 actual slots and 21/21 pairs; AEI-1.5 closeout remains |
| AEI-2 | Extensible Agent Skills | PLANNED |
| AEI-3 | Intelligent context management | PLANNED |
| AEI-4 | Governed commands, workflows and hooks | PLANNED |
| AEI-5 | Specialist agents and local model routing | PLANNED |
| AEI-6 | Causal investigation and bounded repair | PLANNED |
| AEI-7 | Verified institutional learning | PLANNED |
| AEI-8 | Controlled self-improvement | PLANNED |
| AEI-9 | Integrated adaptive Engineering Floor | PLANNED |
| AEI-10 | Intellectual leverage qualification | PLANNED |

## Checkpoint record template (append, never fabricate)

- UTC/local timestamp:
- Roadmap version and milestone/work package:
- Repo, branch, exact commit/tree (code and docs refs separately when needed):
- Explicit authority and limits:
- Changed files/contracts:
- Test/qualification commands, pass/fail markers, evidence paths/IDs/hashes, local/CI/model-free/actual model distinction:
- Security gates and retained baseline:
- Status:
- Blockers or deferred work:
- Next exact actionable step:

## Fresh-chat instruction

Read the above roadmap and this tracker at the recorded documentation ref, and read authoritative project/security documents on the actual code branch identified by owner-host diagnostic. Verify repository, branch, commit/tree and current acceptance before modifying code. AEI-0 is closed; do not turn planned work into an acceptance claim. Proceed through the ordered milestones when prerequisites and authority are satisfied; use local Windows pre-CI, single copy/paste PowerShell blocks, console and clipboard output. Keep production execution disabled; no merge to main without explicit owner authorization. New ideas go into deferred backlog or an owner-approved versioned amendment rather than changing the roadmap.
