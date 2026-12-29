# Roadmap

This is the only roadmap. It says what comes next and in what order. For where things stand, see [current status](CURRENT_HANDOFF.md).

## Finished: the improvement plan of 2026-12-22

A review of the whole codebase produced six milestones. All six are finished. The [full findings](https://claude.ai/artifact/5AFoLSQwZNZz4qG9dpZ7L2) are in the owner's review document, which needs the owner's access.

| Milestone | Outcome | State |
|---|---|---|
| **A. Trust and data safety** | Validation reports real failures. A second copy cannot start on the same data. The database is copied before an upgrade. Reset leaves a usable project. | Merged |
| **B. Repair loop** | A Technical Lead escalation leads to an owner-approved repair plan again, instead of ending the session. | Merged |
| **C. Leftovers** | Finished campaign material is out of the way, and the documents describe the application that exists. | Merged |
| **D. Checks** | The backend tests run in about three minutes. Coverage floors, current API types and frontend lint can be checked on a branch, started by hand since 2026-12-22. Errors keep their cause. | Merged |
| **E. Architecture** | One writer each for jobs and history, no circles between application modules, and a length limit for methods, all enforced by tests. | Merged |
| **F. Windows acceptance** | The owner accepts the result on Windows with real models, with the [checklist](WINDOWS_ACCEPTANCE.md). | Passed on 2026-12-23 for `9bccfa59`, see the [record](WINDOWS_ACCEPTANCE_RECORD.md) |

## Next: Adaptive Engineering Intelligence

The owner approved the direction of the [AEI roadmap](AEI_ROADMAP.md) on 2026-12-15. It is the detailed plan for the work after milestone F. Its first milestone, AEI-0, is closed on `9bccfa59`.

AEI-1, the benchmark, started on 2026-12-24. Every package is built — the scorer and evidence bindings, frozen fixtures and sealed expectations, paired cohort plan, owner-host preflight, and report shape — and no trial has been run. Revision 3 pins the trial model to installed local `qwen3-coder:30b`, and its isolated owner-local Native qualification passed with protected consultations and source-only readback. The trials now need only the owner's authorization over the exact cohort, running order and model, granted before the host is read; nothing in the code can produce it.

AEI-2 and the milestones after it have not started. [AEI_PROGRESS.md](AEI_PROGRESS.md) is the authority on where each one stands; this page only says what comes next.

## Not scheduled

- **Running generated programs.** This stays closed until the owner opens it. The conditions are in [execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md).
- **Agent Framework DevUI.** Only a [compatibility study](DEVUI_1_COMPATIBILITY_SPIKE.md) exists.

## Earlier plans

The earlier plans are in [`archive/docs`](../archive/docs). They no longer say what to do next.

**Archiving them cancels nothing.** Acceptance gates, security requirements and open acceptance steps recorded there still hold until the owner changes them. The main ones are:

- [Implementation plan](../archive/docs/IMPLEMENTATION_PLAN.md): the M0 to M3 gates and the completed Mission Control redesign
- [Development plan v2.0](../archive/docs/DEVELOPMENT_PLAN_V2.md) and [v2 completion plan](../archive/docs/V2_COMPLETION_PLAN.md)
- [AET roadmap](../archive/docs/AET_ROADMAP.md) and its [acceptance audit](../archive/docs/AET_ACCEPTANCE_AUDIT.md)
- [Coordinated roadmap](../archive/docs/COORDINATED_ROADMAP.md) for the Observatory, Agent Knowledge and Engineering Floor work
