# Windows acceptance record

What milestone F actually produced, in the order the [checklist](WINDOWS_ACCEPTANCE.md) runs. One entry
per attempt. Fill a part in when it runs; leave it as it stands until then. This record is the evidence
the AEI baseline refers to, so write what happened, not what was meant to happen.

## Attempt of 2026-12-22

**Accepted candidate:** `e2405e64b23a9fb5a26cec2312ba3be0ef0933c7`, the merge of
[pull request #380](https://github.com/dvdhtzr/CodingAssistant/pull/380) and the head of `main` at the
time of the run. It contains all of milestones A to E.

**Machine and toolchain, as the run reported them:** Windows NT 10.0.26300.0, PowerShell 5.1.26100.10248,
.NET SDK 10.0.405, Node.js v26.13.0.

> The repository pins Node 22 in every workflow and `global.json` asks for .NET SDK 10.0.100 with
> `rollForward: latestFeature`. The SDK difference is what that setting is for. Node 26 is a major
> version above the pin, so this part 1 passed on a runtime the checks never use. That is a difference
> to settle, not a failure of this run.

### Part 1 — automatic checks: PASSED

| Step | Result |
|---|---|
| Install the test browser | passed (0.1 min) |
| Full validation | passed (4.4 min) |
| Database upgrades match the code | passed |
| Read the test results | passed |
| Measure the Windows-only code | passed |
| Real data is unchanged | passed |
| Checkout is unchanged | passed |

.NET tests: 2019 run, 0 failed, 75 skipped. This is the first Windows run that covers milestones A to E,
and the first since 2026-12-19.

**Coverage baseline: 1738 of 3473 lines (50%) across 36 files with Windows-only code.** There is no pass
mark; this first measurement is the baseline, as the checklist says. Read the shape rather than the
number:

- The files milestone A changed are well reached: `DataDirectoryLease.cs` 91%, `DatabaseBackup.cs` 91%,
  `SqliteDatabase.cs` 88%, `CodingAssistantServices.cs` 89%.
- Every file at 0% is in `CodingAssistant.NativePilot` (`Execution` and `Persistence`). That code is
  behind the closed execution gate and never runs, so those zeros are the gate holding, not a test gap.
  A figure that excludes `NativePilot` is the one to compare future runs against.

Open question from this part: the 75 skipped tests. Their reasons are in `skipped-tests.txt` in the
report folder. Any test skipped *because* the host is Windows would undercut the point of the run, so
the reasons belong in this record before part 1 is called done.

### Part 2 — one real project: not run

- [ ] Discovery, requirements, architecture and plan each end in something the owner can approve.
- [ ] Source generation finishes.
- [ ] The Lead and QA reviews finish.
- [ ] A confirmed defect leads to a repair proposal, and no repair starts before the owner approves it.
- [ ] After approval, the repair and its independent recheck finish.
- [ ] No step needed a manual fix to a file or the database.

Milestone B's repair loop has only ever run against scripted model replies. If the reviews find no
defect, plant one, as the checklist directs: a part 2 that never triggers an escalation leaves the
least-proven behaviour in the application still unproven.

### Part 3 — restart during a long run: not run

- [ ] The application starts, and the job shows as interrupted instead of running.
- [ ] Nothing started again by itself.
- [ ] The step can be resumed or started again from the page.
- [ ] A second copy refuses to start on the same data directory, and the running job continues.

### Part 4 — upgrade, reset and restore, on a copy: not run

- [ ] Existing projects open and look right.
- [ ] A database change leaves a copy in `data\backups` from before the upgrade.
- [ ] Reset leaves a usable project.

### Outcome

Milestone F is **not accepted**: part 1 passed, parts 2 to 4 have not run. No run with real models has
been recorded against this candidate.
