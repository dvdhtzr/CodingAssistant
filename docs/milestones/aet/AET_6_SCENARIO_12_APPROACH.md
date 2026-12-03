# AET-6 — Scenario 12 approach: durable messages and assignments survive interruption without duplicate execution

Status: **Approach A selected 2026-12-03. Plan proposed below; awaiting owner approval before the red run.** Untracked; not committed.

## 1. What the scenario requires

Roadmap and audit row 12: *"Durable messages and assignments survive interruption without duplicate execution."* Audit evidence (v1 names): "interrupted lease cannot accept late result", "owner resumes exact interrupted collaboration session", "interrupted proposal cannot capture transport", `tests/test_m1_run_ledger.py`. Status: MF (model-free partial). Audit basis: deterministic durability and no-replay behaviour.

Three claims need evidence in v2:

1. A message or assignment written before an interruption is still there after restart, and is not lost or silently re-sent.
2. Work that was in flight at interruption is marked interrupted and is **not** executed again automatically.
3. A late result from an interrupted lease or job is refused, and does not change state.

## 2. What v2 already has

- **Startup interruption sweep.** `JobRunner.RecoverAsync` marks every Queued, Admitted or Running job Interrupted (`JobRunner.cs:41`). `InferenceGate` marks active leases Interrupted at startup (`IInferenceLeaseStore.InterruptActiveAsync`). Activity events `JobInterrupted` and `OllamaRequestInterrupted` record each one.
- **No auto-retry.** `ProjectDraftState` records "nothing will auto-retry" for an interrupted draft. `RepairCycleHandler` says an interrupted repair "is recorded on its child run and is never replayed" (`RepairCycleHandler.cs:15`).
- **Late results refused.** `InferenceSession` throws `InferenceLeaseInterrupted` when `FinishAsync` finds the lease already interrupted (`InferenceGate.cs:139`).
- **Durable messages.** `EngineeringMessage` (domain, `EngineeringLedger.cs`) is saved with the assignment transition it records, with `Sequence`, `PlanRevision`, and source and plan hashes. The engineering-messages read endpoint exists.
- **Replay guard on admission.** `RepairCycleService.AdmitAsync` returns `RepairCycleAdmission` that distinguishes a new cycle from "replayed an exact current one" (`RepairCycleService.cs:36`). A duplicate admission is therefore not a second execution.

## 3. What is missing or unproven

- **No end-to-end interruption test for messages and assignments.** Existing tests cover the sweep for jobs and leases separately. Nothing shows that an `EngineeringMessage` written before a restart is still readable, in order, with the same `Sequence`, after the real store reopens.
- **No test that an interrupted engineering run does not run again on restart.** The no-replay statement is in a comment and in the repair path. It is not pinned for the engineering run path (`EngineeringRunHandler`).
- **No test that a late result from an interrupted Lead or QA review is refused.** `LeadReviewHandler` stops the review as `Interrupted` on cancellation, but no host test feeds a completion after the interruption.
- **No Technical Lead lease.** v2 has no collaboration coordinator and no Technical Lead decision record (AET-6 review §2). Whether a Technical Lead call runs under an inference lease is **unverified**; this must be checked in code before the plan is written.
- **v1 names have no v2 counterpart.** "Owner resumes exact interrupted collaboration session" has no v2 feature. It is out of scope for model-free closure unless the owner decides a v2 resume path is required.

## 4. Approaches

**A. Model-free durability and no-replay tests through the real stores (recommended).**
Write host tests against the real SQLite stores and the real `JobRunner.RecoverAsync`, with a scripted fake model. Cover: (1) an engineering message and its assignment survive a store reopen with the same sequence; (2) an engineering run or job in flight at restart is Interrupted and is not picked up again by a worker; (3) a late Lead or QA completion after interruption is refused and leaves the review Interrupted; (4) a second admission of the same repair cycle replays and does not start a second job. Production change: none expected; add one only if a test shows a gap.
- Pros: proves the three claims through the real stores; no new persistence or governance surface; matches the audit's deterministic basis.
- Cons: the "session resume" v1 evidence is not covered; the Technical Lead lease question stays open unless step 1 of the plan finds a lease for it.

**B. New durable collaboration and assignment ledger.**
Add a collaboration session record that the owner can resume, with its own state machine, and tests for resume after interruption.
- Pros: covers the v1 "owner resumes exact interrupted collaboration session" wording directly.
- Cons: a new domain concept and persistence, which is the AET-6 port work not yet decided. It adds surface that Scenario 12 does not require. It duplicates the engineering message ledger.

**C. Policy-only tests.**
Domain tests on `JobRunner` and `InferenceLease` state transitions only, with no store reopen and no host run.
- Pros: cheapest.
- Cons: does not exercise persistence or restart order, which is the risk the scenario names. I would not stop here.

## 5. My recommendation

**A.** The sweep, the no-replay rule and the late-result refusal already exist in code. What is unproven is that they hold across a real restart and through the real stores. A proves that at the depth the scenario names. B adds a resume path the scenario does not state; I would revisit it only if the owner decides v2 must resume an interrupted collaboration session.

## 6. Decisions needed from the owner

1. **Approach.** A (recommended), B, or C.
2. **Technical Lead lease.** Must a Technical Lead call run under an inference lease so that an interrupted call is covered by the same late-result refusal? Under A I would first check the code; if no such call exists, the test covers Lead and QA reviews and the Technical Lead case is recorded as not applicable in v2 until AET-6 adds it.
3. **Resume wording.** Is "owner resumes the exact interrupted session" required for closure, or is "interrupted work is recorded and not replayed" enough? Under A I assume the second.

## 7. What I have not verified

- Whether `EngineeringRunHandler` has any restart path that re-queues a run (not checked in this proposal; the plan will check it first).
- Whether `EngineeringMessage` rows are written in the same transaction as the assignment transition. The domain comment says they are saved together; the store code is not yet read.
- Whether the Lead and QA review stores reject a completion whose job is already Interrupted (the late-result test would show this).

## 8. Findings from the follow-up read (before the plan)

- **Resume exists.** `EngineeringRunState.Resume` creates a new run from the latest Failed or Interrupted run of the same plan. It carries only the contiguous completed prefix and its exact saved files, and refuses a stale source run (`StaleSourceRun`) or a repair child (`ResumeNotAvailable`). So the v1 "owner resumes the interrupted session" wording has a v2 counterpart. Owner decision 3 is therefore narrower: resume is in scope as a no-duplicate test, not a new feature.
- **Messages are saved with the transition.** `EngineeringMessage.Record` is called from the run state, and `EfEngineeringStore.MessagesAsync` reads them by `Sequence`. The same-transaction question is still to check in the store save path.
- **Engineering run restart.** `EngineeringRunHandler.AdmitAsync` refuses any run not in `Running`, and `RunAsync` re-reads the run before each task. A run interrupted at restart is no longer `Running`, so a re-admitted job should stop without new work. The plan pins this.
- **Lead and QA completion** go through `CompleteCoreAsync`. Whether that rejects a completion whose job is already Interrupted is not yet read; the late-result test decides it.

## 9. Proposed plan (test-first, owner approval required)

Production change expected: none. Each step is red first, then green only if the red run shows a real gap.

1. **Message durability across reopen.** Host test: write an assignment and a completion message through the real SQLite store, dispose the host, reopen, and read `MessagesAsync(after: 0)`. Expect the same `Sequence` order, `Kind`, `From`/`To` and hashes.
2. **Interrupted engineering run is not run again.** Host test: a run whose job is Running is marked Interrupted by `JobRunner.RecoverAsync`; a worker pass then runs nothing for it. Expect the run stays Interrupted, no new source write, no new `EngineeringMessage`.
3. **Resume does not re-execute carried work.** Host test: an interrupted run with two tasks, one completed. Resume it. Expect the new run carries the completed task's files unchanged, the scripted engineer is called only for the remaining task, and the source run is unchanged.
4. **Late Lead result is refused.** Host test: a Lead review job is cancelled mid-file (Interrupted), then a completion is attempted for that job. Expect `DomainException` or no state change; the review stays Interrupted with no completed assessments.
5. **Repeated repair admission replays.** Host test: admit the same repair cycle twice. Expect one job, the second admission reported as a replay, and no second engineer call.
6. **Negative paths.** Resume of a Running run and resume of a repair child are refused (`ResumeNotAvailable`); a message read with an unknown project returns nothing.

Stop point: I will show the red run for steps 1–6 and stop before any implementation. Based on Scenario 8, steps 1, 2, 5 and 6 may already pass. If they do, I will report that the existing code satisfies them and ask whether passing tests alone close the scenario, as they did for Scenario 8.

## 10. Red run result (2026-12-03)

- Step 2 test added to `v2/tests/CodingAssistant.Host.Tests/EngineeringEndpointTests.cs` (`Interrupted_engineering_run_is_not_run_again_and_its_late_reply_saves_nothing`). It **passes on existing code**: no red, no production change.
- Step 4 is already covered by `Lead_review_startup_interrupts_unscheduled_admission_without_replaying_it` and `Lead_review_refuses_report_without_matching_inference_lease` (`LeadReviewWorkflowTests.cs`).
- Step 5 is already covered by `Repair_admission_replays_exactly_and_refuses_stale_parent_or_duplicate_active_work` (`RepairCycleWorkflowTests.cs`) and `Restart_interrupts_an_inflight_repair_and_a_late_reply_neither_replays_inference_nor_saves_source`.
- Step 3 (resume does not re-run carried work) is **not written**: the existing engineering fixture has one task, so there is no completed prefix to carry. It needs a two-task plan fixture.
- Step 1 full reopen (new host over the same data directory) is **not written**: `TestHost` uses a fresh data directory per instance. The step 2 test checks message kinds survive the in-process restart only.

## 11. Build result for steps 1 and 3 (2026-12-03)

Seams added to the host tests only (no production change): `TestHost.Open(dataDirectory, retainDataDirectory)` reopens a data directory after the first host is disposed; `ScriptedChat.EngineerScript` gives a per-call engineer answer and gate; `ScriptedChat.PlanReply` replaces the plan, with a `TwoTaskPlan` fixture (the second task depends on the first).

- `Resumed_run_carries_completed_work_and_does_not_run_it_again`: passes. Task one is saved, task two is gated and interrupted, its late answer saves nothing, and resume generates only task two (engineer calls +3 in total). Files are `index.html` and `app.js`. No `TaskAssignment` for `notes-page` appears in the resumed run.
- `Engineering_messages_and_run_survive_a_restart_on_the_same_data_directory`: passes. Message sequence, kind, run and work item are identical after a real host reopen, and the run stays Generated.
- Full host test project: 313 total, 0 failed.

No red was produced for any of steps 1–3. The existing code satisfies them, and the new tests are characterization of that behaviour. Step 6 (refusing resume of a running run) is still not written.

## 12. Step 6 result (2026-12-03)

- `Resume_is_refused_while_the_run_is_still_running`: passes. Resume of a running run returns Conflict `RESUME_NOT_AVAILABLE`; the run then finishes Generated. The engineering endpoint tests pass (7 of 7).
- Not written: the plan's "message read with an unknown project returns nothing" check. Unknown-project handling is an endpoint concern and is not covered here.

## 13. Unknown-project check (2026-12-03)

- `Messages_for_an_unknown_project_are_not_returned`: passes. An unknown project returns 404 `NOT_FOUND` from the engineering messages endpoint, so no messages leak. The engineering endpoint tests pass (8 of 8).
- All six plan steps are now covered: steps 1 and 3 are new tests, steps 2 and 6 are new tests, and steps 4 and 5 are existing tests.
