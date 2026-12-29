# Current status

This page says where the project stands. Keep it to one page: replace what is out of date instead of adding to the top. Detailed history belongs in pull requests.

**As of 2026-12-28**

## What works

- One application at the repository root: a .NET 10 host with a React frontend. The former v1 application is gone from the tree.
- An owner can go from an idea, through an approved specification, architecture and plan, to generated source and independent static review. All inference runs on local Ollama models.
- When the Technical Lead escalates findings, the application saves a repair plan. Nothing runs until the owner classifies the findings and authorizes the repair.
- The owner can decide on each finding, approve a repair and have it checked by a separate model. Three such rounds ran with real models.
- A public GitHub project can be opened, explained in a guide, and, when the owner allowed that exact version, [built, tested and started in Docker](qualification/REPOSITORY_RUNS.md). Only LessonForge `dea240c1` is allowed.
- Every page sits in one engineering-workstation shell with four regions that a route change never moves: a
  navigation rail on the left, the page in the middle, an inspector on the right, and a session log across the
  foot. The log reads the existing activity feed only, can be paused and frozen, and the inspector copies a safe
  diagnostic block with no prompts, model responses, source text or tokens in it. Both read one shared display
  state, so they cannot disagree about what is on screen. The palette is measured rather than asserted:
  every painted text run, every edge that carries a state, every control's own box and the seams between the
  four regions are held to the WCAG ratios, in both themes, on every route.
- The Observatory and repair coordination are destinations in that shell, under Resources, instead of a second
  bundle in another tab. Only the inner project-scoped workspace moved; the Host still serves the standalone
  `/observatory` route unchanged, and the feature flag still decides whether the destinations appear.
- Overview draws the command map as a topology: the Product Owner at the centre, five spokes around it, an
  assignment edge out and a return edge back. Every edge is anchored at the hub, so no spoke-to-spoke route can be
  drawn, and an edge lights only where a lease or an assignment is actually recorded.
- Team, Engineering, Quality & Delivery and History each open with a canvas of the same kind, derived from the
  readback that page already holds: the run and its tasks and written source; the source, each review and what it
  found; the hub, the assignments in force and the roles holding them; the newest saved events by who recorded
  them. Selecting a node fills the inspector. A page with nothing saved says so rather than drawing a frame, and
  the existing controls are unchanged below the canvas.
- The Product Owner page draws the same canvas over its two views: the requirements, the choices made against
  them, the plan they produced, and the engineering waiting on an approved one. Knowledge draws what a retrieval
  actually selected, with the similarity and offsets the host measured. Capabilities draws each approved grant
  under the role it was approved for, with any invocation recorded against it.
- A selected inference round reports how well each fact is known: OBSERVED, DERIVED, ESTIMATED, UNAVAILABLE, NOT
  APPLICABLE or REQUIRES VERIFICATION. Token counts come from the provider and are exact. Temperature, the context
  window, quantization, distillation, attention weights, model confidence and queue wait are marked unavailable
  rather than guessed at.
- Local model routing is configurable per role (`ProductOwner`, `SolutionArchitect`, `TechnicalLead`,
  `SoftwareEngineer`, `LeadSoftwareEngineer` and `QaEngineer`) through owner-local settings, with the existing
  grouped settings retained as fallbacks and no automatic model substitution.
- Full consolidated validation passes on the owner's Windows machine: 2,637 .NET tests ran with 2,550
  passed and 87 explicit skips; the frontend model and browser suites passed 186 and 55 tests respectively
  (2026-12-28).

## What does not

- **Generated programs are not built or run**, apart from one approved run in Docker. The execution gate is closed. See [execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md). "Try the page in Docker" on the Quality page has the whole path, but only [hand-written samples](qualification/SIMPLE_WEB_TEST_LISTS.md) may run.
- A project cannot be shown as "Done": the last condition, `BEHAVIORAL_CONTRACT_REVIEW_REQUIRED`, has no button.
- "Reset workflow" starts on the scope "QA / Quality" and does not say when it removed nothing.

## What is happening now

**The improvement plan is finished.** Its last milestone, F, the Windows acceptance, passed on 2026-12-23 for `main` at `9bccfa59`, with real models and the owner at the machine. The [acceptance record](WINDOWS_ACCEPTANCE_RECORD.md) has the evidence, the failed attempts and the weak points of the result.

`main` at that commit also holds the four-step Quality & Delivery page, one next step on every project page, and "Open a GitHub project" without its Risks section. The unattended run that began this work is in [the run record](RUN_2026-12-23.md).

Since then `main` has taken the console redesign (`b03fb7fb`), the keyboard and screen-reader pass that came with it, and the contrast work that measured the palette and raised the edges carrying meaning (`6c13cb88`, `3d63a6fa`). None of that is an AEI milestone; it is owner-directed work on the shell.

**AEI-1 is under way, and stops short of its trials.** AEI-0 is closed on the same commit. AEI-1, the
benchmark, started on 2026-12-24: the scorer, frozen fixtures and sealed expectations, paired cohort plan,
owner-host preflight and report shape are all built, and no trial has been run. Revision 3 pins the trial
model to installed local `qwen3-coder:30b`; its isolated owner-local Native qualification passed with
protected consultations and source-only readback. The fresh cohort authorization remains ungranted. See
[AEI progress](AEI_PROGRESS.md), which is the authority on all of it.

Nothing merges into `main` without the owner's explicit approval.

## What waits for the owner

- The benchmark trials of AEI-1. Qualification is complete and the harness is waiting. A passing preflight
  authorizes nothing; the trials still need the owner's authorization over the exact cohort, running order
  and model. The fresh phrase is in [AEI progress](AEI_PROGRESS.md), and an authorization naming anything
  else is refused.
- Running generated code in Docker: the first three steps are built. One exact generated version [ran once](qualification/SIMPLE_WEB_TEST_LISTS.md) with the owner's yes (2026-12-23). Switching it on for all simple web projects still needs the owner's own yes.
- The unfinished Windows runner work, which is not in `main` and exists only on the owner's machine.
- Acceptance steps that the archived records leave open: AET-11 and the Engineering Floor hands-on review (EF6). The Windows acceptance did not cover them.
- The items in the "Waiting for dave" table of [the run record](RUN_2026-12-23.md) that are still open.

## Before you change anything

Read [AGENTS.md](../AGENTS.md). Earlier versions of this page, 325 KB of dated checkpoints, are in the [archived handoff](../archive/docs/CURRENT_HANDOFF.md).
