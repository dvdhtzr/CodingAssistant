# Windows acceptance record

What milestone F actually produced, in the order the [checklist](WINDOWS_ACCEPTANCE.md) runs. One entry
per attempt. Fill a part in when it runs; leave it as it stands until then. This record is the evidence
the AEI baseline refers to, so write what happened, not what was meant to happen.

## Attempt of 2026-12-22

**Accepted candidate:** `e2405e64b23a9fb5a26cec2312ba3be0ef0933c7`, the merge of
[pull request #380](https://github.com/dvdhtzr/CodingAssistant/pull/380) and the head of `main` at the
time of the run. It contains all of milestones A to E. Parts 2 to 4 use a later commit, `7a8573ca`; see
"Part 1 again" below.

**Machine and toolchain, as the run reported them:** Windows NT 10.0.26300.0, PowerShell 5.1.26100.10248,
.NET SDK 10.0.405, Node.js v26.13.0.

> At the time of the run every workflow pinned Node 22, and `global.json` asked for .NET SDK 10.0.100 with
> `rollForward: latestFeature`, which allows SDK 10.0.405. The Node difference was settled after the run by
> moving the workflow pin to Node 26. Node 22 support ends on 2027-04-30, Node 26 is supported until
> 2029-04-30, and part 1 passed on 26.13.0. The workflows have not been run with Node 26.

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

**The 75 skipped tests.** Their reasons are in `skipped-tests.txt` in the report folder.

- 72 are opt-in: 10 need a Node path and hash, 4 need a pinned diagnostic, 1 is a helper process for another
  test, and 57 are checks the owner starts.
- 3 were skipped because the machine runs Windows. One of them,
  `Unsupported_platform_cannot_create_or_read_key`, tests other systems, so that skip is right. The other
  two left gaps: nothing checked on Windows that a redirected data folder is refused, or that a data folder
  other accounts can open is refused.

Both gaps were closed after the run of `e2405e64`, so these tests are not part of its result:

- `Redirected_data_directory_is_refused` now also runs on Windows, with a directory junction.
- `Windows_storage_is_owner_private` is new. It checks that a new data folder does not inherit access, that
  only the current user, SYSTEM and Administrators can open the folder and the database file, and that
  either one is refused once Everyone can read it.

Each new check was seen to fail with the matching product check switched off. On 2026-12-22, on the same
machine, the Infrastructure tests then gave 203 run, 0 failed, 6 skipped, and the Architecture tests 28 run,
0 failed, 0 skipped. The complete part 1 script was then run again with these tests; see "Part 1 again" below.

Still untested: the refusal of a data folder or file with the wrong owner. Setting that up needs
administrator rights.

### Part 1 again on 7a8573ca - PASSED

[Pull request #381](https://github.com/dvdhtzr/CodingAssistant/pull/381) and
[pull request #382](https://github.com/dvdhtzr/CodingAssistant/pull/382) were merged after the run of
`e2405e64`, so the complete script was run once more on the new head of `main`,
`7a8573ca2cdc86d38dddb3a5648045a7732542ce`. It passed on the first try, in 5.5 minutes, on the same machine
and toolchain. **This commit is the candidate for parts 2 to 4.**

- .NET tests: 2020 in total, 1946 passed, 0 failed, 74 skipped.
- 72 of the skipped tests are the same opt-in tests as before. The other 2 were skipped because the machine
  runs Windows, and neither leaves a gap. `Storage_is_owner_private` tests Unix permissions, and
  `Windows_storage_is_owner_private` ran and passed in its place.
  `Unsupported_platform_cannot_create_or_read_key` tests other systems.
- `Redirected_data_directory_is_refused` ran on Windows and passed.
- Coverage of files with Windows-only code: 1742 of 3473 lines (50%).
- The real data and the checkout were unchanged.
- The refusal of a data folder or file with the wrong owner is still untested.

The report folder was copied to
`%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence\part1-7a8573ca` on the owner's machine. It is
not in the repository.

### Part 2 — one real project: in progress

Runs on `7a8573ca`, with the project "Restaurant Bill". Its requirements deliberately include rules that small
models often miss: strict number input, and amounts in whole cents.

- [ ] Discovery, requirements, architecture and plan each end in something the owner can approve. The owner
  gave these approvals in the application. Still open: dave to confirm that no step needed a manual fix.
- [x] Source generation finishes. 7 of 7 tasks completed, with one model call each, of 42 to 101 seconds.
- [ ] The Lead and QA reviews finish.
- [ ] A confirmed defect leads to a repair proposal, and no repair starts before the owner approves it.
- [ ] After approval, the repair and its independent recheck finish.
- [ ] No step needed a manual fix to a file or the database.

**First Lead review: FAILED** on 2026-12-22 at 16:15:43 UTC with `LOCAL_MODEL_UNAVAILABLE`, after one model
call. No QA review existed yet.

- Ollama answered HTTP 500 after 17.27 seconds, when the model had written about 812 tokens. Ollama was
  running, the model was loaded, and the logs show no memory error.
- Probable cause, not proven: Ollama's limit on repeated tokens, which ends the answer with an HTTP 500.
  Ollama 0.40.25 logs that reason only at debug level, and debug logging was off.
- Finding: `LOCAL_MODEL_UNAVAILABLE` hides the error text that Ollama returned.
- Finding: the application does not retry a review after an HTTP 500.

**Second Lead review: FAILED** on 2026-12-22 at 16:21:35 UTC, again with `LOCAL_MODEL_UNAVAILABLE`. The owner
started it at 16:20:46 UTC. It made three model calls, all for `index.html`, and never reached `tests.html`.
There was still no QA review.

- Calls 1 and 2 returned complete answers (HTTP 200 after 19.91 and 21.64 seconds, about 1425 and 2008
  tokens). The application rejected both in validation with `MODEL_OUTPUT_REJECTED`.
- Call 3 ended like the first review: HTTP 500 after 6.77 seconds and about 588 tokens.
- Finding: the reason for each rejection is not known. The application determines one, but the review job
  discards it, and the rejected answers are not stored.
- Finding: the page shows only the last error, so the two rejected answers are not visible there.

**Usability:** dave reported at 16:22Z that the Quality & Delivery page does not make the next step clear:
after the failed review the start buttons were hard to find among the evidence text.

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

Milestone F is **not accepted**: part 1 passed, part 2 is in progress, and parts 3 and 4 have not run.
