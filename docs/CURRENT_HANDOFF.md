# Current status

This page says where the project stands. Keep it to one page: replace what is out of date instead of adding to the top. Detailed history belongs in pull requests.

**As of 2026-12-23**

## What works

- One application at the repository root: a .NET 10 host with a React frontend. The former v1 application is gone from the tree.
- An owner can go from an idea, through an approved specification, architecture and plan, to generated source and independent static review. All inference runs on local Ollama models.
- When the Technical Lead escalates findings, the application saves a repair plan. Nothing runs until the owner classifies the findings and authorizes the repair.
- The backend and frontend automated tests pass on Linux. The last full run on the owner's Windows machine was on 2026-12-19, before milestones A to E below.
- Milestones A to E of the improvement plan are merged into `main` (pull requests #348 to #379, 2026-12-22, each with the owner's approval).

## What does not

- **Generated programs are never built or run.** The execution gate is closed. See [execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md).
- The restored repair plan has only been tested with scripted model replies.
- No run with real models has been recorded since the move.

## What is happening now

An unattended run on 2026-12-23 produced three local branches, each made from the one before and
none pushed: `claude/run-2026-12-23-1-ui` (a calmer Quality & Delivery page, plain wording across
the other pages, and a saved reason when a local model cannot be loaded),
`claude/run-2026-12-23-2-cycle` (the repair cycle now names its round, counts what is still open,
leads to the next round, and ends in "Done" or a named "Stopped"), and
`claude/run-2026-12-23-3-github` (a commit import now reads README, other `.md` files and `.yml`
workflow files, and says in plain words what was left out and why). Full validation ends at the
same two `RehearsalScriptTests` on every one of them, because another copy of the application is
listening on port 5199; **no stage of that run is called passed.** The whole account, with test
numbers and what was not built, is in [the run record](RUN_2026-12-23.md).

Pull request 390 made Quality & Delivery four steps (Review, Decide, Repair,
Check) with one main button and the other options beside it. The owner approved the design and
one-click approvals on 2026-12-23. The host and its checks are unchanged. It holds the
validation result and the trial with real models, and was merged into `main` on 2026-12-23.
Part 1 of the Windows acceptance passed on the same content.

The branch `claude/project-thread-9s1o21`, restarted from that merge, gives Overview, Product Owner,
Team and Engineering the same style: one next step, one main button, the other options beside it and
the rest under Details. Every approval still sends the exact saved versions. The host is unchanged.
Together with the GitHub project guide below, it was merged into `main` on 2026-12-23 at `523d8699`,
on the owner's approval. On exactly that commit, full validation passed, a new project ran from the
first question to both reviews with real models, and a guide of a real repository was written.

The branch `claude/project-thread-g8yzxw`, merged at the same time, adds "Open a GitHub project": the owner
pastes the address of a public repository or of one commit, the app reads facts from that exact commit without
a model, and a local model writes a guide in which every statement names a file and lines that the app checked.
In the trial with one real repository and a real model, the descriptions were mostly right, but none of the
listed risks was useful and several were wrong. The owner had the Risks section removed; that was merged into
`main` on 2026-12-23 at `b010ab65`, after full validation and one more real guide on exactly that commit.

A code review finished on 2026-12-22. Its improvement plan has six milestones, A to F, listed in the [roadmap](ROADMAP.md). A to E are merged into `main`. Pull request 384 (M1 run tracking) was merged on 2026-12-23. Stages 1 and 2 of the unattended run, pull requests 385 and 386, were merged into `main` on the owner's instruction, without a clean validation run; 387, stage 3, was merged the same day. F, acceptance on Windows, is the only step left in the plan: part 1 passed, part 2 is in progress, and parts 3 and 4 have not run. See the [acceptance record](WINDOWS_ACCEPTANCE_RECORD.md). Nothing else merges into `main` without the owner's explicit approval.

## What waits for the owner

- Milestone F: the [Windows acceptance](WINDOWS_ACCEPTANCE.md) checklist against `main`, with real models. Part 1 is one unattended script and confirms A to E on Windows; parts 2 to 4 need a person.
- Acceptance steps that the archived records leave open: AET-11, the Engineering Floor hands-on review (EF6), and the AEI-0 baseline.
- The eleven items in the "Waiting for dave" table of [the run record](RUN_2026-12-23.md), the first of which is closing every copy of the application so the validation script can pass.

## Before you change anything

Read [AGENTS.md](../AGENTS.md). Earlier versions of this page, 325 KB of dated checkpoints, are in the [archived handoff](../archive/docs/CURRENT_HANDOFF.md).
