# Windows acceptance record

What milestone F actually produced, in the order the [checklist](WINDOWS_ACCEPTANCE.md) runs. One entry
per attempt. Fill a part in when it runs; leave it as it stands until then. This record is the evidence
the AEI baseline refers to, so write what happened, not what was meant to happen.

## Attempt of 2026-12-22

**Accepted candidate:** `e2405e64b23a9fb5a26cec2312ba3be0ef0933c7`, the merge of
[pull request #380](https://github.com/dvdhtzr/CodingAssistant/pull/380) and the head of `main` at the
time of the run. It contains all of milestones A to E. Part 2 went on with later commits, and the current candidate
is `9bccfa59`; see "Part 1 a ninth time" below.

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
and toolchain. This commit was the candidate for parts 2 to 4 until `026d5de1` replaced it; see "Part 1 a third time".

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

### Part 1 a third time, on b837bd74 - PASSED

The reviews in part 2 failed on `7a8573ca`, so the product was changed. The complete script was run on the
result, `b837bd741a7456ffc16cd6d1e5fe9f518ec35444`, in a clean checkout on the same machine and toolchain. It
ran from 2026-12-23 00:16:32 to 00:22:20 UTC (19:16 to 19:22 on 2026-12-22, local time) and passed on the
first try. Full validation took 5.6 minutes.

[Pull request #383](https://github.com/dvdhtzr/CodingAssistant/pull/383) then merged it into `main` as
`026d5de1344896eb61169ed5c01c56874cccd688`. Both commits have the same git tree, so the result also holds for
the merge. `026d5de1` was the candidate for parts 2 to 4 until `e02d1d1f` replaced it; see "Part 1 a fourth
time".

- .NET tests: 2059 in total, 1985 passed, 0 failed, 74 skipped. The skipped tests and their reasons are the
  same as in the run of `7a8573ca`.
- Web tests: 87 unit tests and 10 browser tests passed.
- Coverage of files with Windows-only code: 1743 of 3473 lines (50%).
- The database upgrades match the code. The real data and the checkout were unchanged.

The report is in
`%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence\part1-final\report-1` on the owner's machine. It
is not in the repository.

### Part 1 a fourth time, on e02d1d1f - PASSED

Pull requests #384 to #388 were merged after `026d5de1`. They change the Quality & Delivery page and the repair
cycle, among other things, so the complete script was run again on the new head of `main`,
`e02d1d1f01af4d6ee945b09086b14798a1803dd6`, in a clean checkout on the same machine and toolchain. It ran on
2026-12-23 from 15:03:20 to 15:08:38 UTC (10:03 to 10:08 local time) and passed on the first try. Full
validation took 5.1 minutes. `e02d1d1f` was the candidate for parts 2 to 4 until `4ad1cb12` replaced it; see
"Part 1 a fifth time".

- .NET tests: 2085 in total, 2011 passed, 0 failed, 74 skipped.
- Web tests: 92 unit tests and 10 browser tests passed.
- Coverage of files with Windows-only code: 1748 of 3478 lines (50%).
- The database upgrades match the code. The real data and the checkout were unchanged.

**Known fault in this commit, fixed in `4ad1cb12`: the recheck fails when the owner has rejected a finding.**
Part 1 did not notice it, because no test ran a recheck with a rejected finding.

- If at least one finding is classified as anything other than `ImplementationDefect`, the recheck ends as
  Failed with `SOURCE_CHANGED`. The repair cycle then stops with `RepairRecheckUnsuccessful`, and the
  application does not start a second recheck for the same repair.
- Cause: since pull request #386, `RepairRecheckHandler` gives such a finding the result `OwnerRejected`, but
  `EfRepairRecheckStore.CompleteAsync` still expects only the older results and refuses to save the recheck.
- Proof: a temporary test with two findings, in a separate copy with scripted model replies. With both classified
  as defects the recheck succeeded. With one classified as `NonBlockingImprovement` it failed as described. With
  a trial fix in `EfRepairRecheckStore.cs` both passed. The trial fix itself was not used; the product
  fix came with pull request #389.
- Effect on part 2: the saved Lead review has 5 wrong findings, so an honest classification leads to this fault.
  The recheck should not be authorized on this commit.

The report, the temporary test and the trial fix are in
`%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence\part1-e02d1d1f` on the owner's machine. They are
not in the repository.

### Part 1 a fifth time, on the recheck fix - PASSED

[Pull request #389](https://github.com/dvdhtzr/CodingAssistant/pull/389) fixes the fault above. The complete
script ran on its head, `80019711a1da4b80d8f71ef92fed101b63800e1e`, in a clean checkout on the same machine and
toolchain, on 2026-12-23 from 15:32:00 to 15:36:46 UTC (10:32 to 10:36 local time). It passed on the first try.
Full validation took 4.6 minutes.

**The merge came before the result.** The pull request was merged at 15:32:17 UTC, 17 seconds after the run had
started, although it was meant to be merged after a passed run. The merge is
`4ad1cb1212cdcca6ea20fa93bb888e8ae884b215`. It has the same git tree as `80019711`, so the result also holds for
it. `4ad1cb12` was the candidate for parts 2 to 4 until `07c92646` replaced it; see "Part 1 a sixth time".

- .NET tests: 2096 in total, 2022 passed, 0 failed, 74 skipped. The skipped tests are the same as in the run of
  `e02d1d1f`.
- Web tests: 93 unit tests and 10 browser tests passed.
- Coverage of files with Windows-only code: 1747 of 3478 lines (50%).
- The database upgrades match the code. The real data and the checkout were unchanged.

What changed for part 2:

- A recheck is saved for every classification the owner can choose. 7 of the 9 new recheck tests fail without
  the fix.
- After a recheck the page leads to the next round: Lead review, classification, repair, recheck.
- Two rounds were clicked through twice on throwaway copies of the saved project, with scripted model replies.
  That shows that the steps work. It says nothing about the real models, and it does not count for part 2.

Known limit: after the last round the page stops at "Look at what is still missing" with
`BEHAVIORAL_CONTRACT_REVIEW_REQUIRED`. The Host has calls for that review, but the page has no button for it, so
the page cannot reach "Done". This acceptance gate was not changed; the owner decides how to handle it.

The report is in
`%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence\part1-80019711\report-1` on the owner's machine.
It is not in the repository.

### Part 1 a sixth time, on the new review page - PASSED

[Pull request #390](https://github.com/dvdhtzr/CodingAssistant/pull/390) makes Quality & Delivery four steps:
Review, Decide, Repair, Check. dave had approved the design, and it changes no C# code. The complete script ran on
its head, `ebfa24fff13e90632c5cf28b91705f0be2d37cf5`, in a clean checkout on the same machine and toolchain, on
2026-12-23 from 17:09:07 to 17:13:40 UTC (12:09 to 12:13 local time). It passed on the first try. Full validation
took 4.4 minutes.

dave approved the merge at 17:07:08 UTC, and the pull request was merged at 17:07:23 UTC, before this run started.
The merge is `07c92646f70135fa7972c9a1a8e1fc8de908db2e`. It has the same git tree as `ebfa24ff`, so the result also
holds for it. `07c92646` was the candidate for parts 2 to 4 until `9bccfa59` replaced it; see "Part 1 a ninth time".

- .NET tests: 2096 in total, 2022 passed, 0 failed, 74 skipped. The skipped tests are the same as in the run of
  `80019711`.
- Web tests: 100 unit tests and 13 browser tests passed.
- Coverage of files with Windows-only code: 1748 of 3478 lines (50%).
- The database upgrades match the code. The real data and the checkout were unchanged.

The path from the saved fix plan to the finished recheck was then clicked through once on a throwaway copy of the
saved project, with scripted model replies. It does not count for part 2.

The report is in
`%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence\part1-ebfa24ff\report-1` on the owner's machine.
It is not in the repository.

### Part 1 a seventh time, on the new pages and the GitHub guide - PASSED

`main` moved to `523d869907e187a6a1f2b2ccc2fb386c56ae12c5` on 2026-12-23. It adds the new project pages, the guide to a public
GitHub project and one database migration, `ProjectGuides`. The complete script ran on this commit in `C:\ca-acceptance`, on
the same machine and toolchain, from 20:02:46 to 20:08:34 UTC. It passed on the first try. Full validation took 5.6 minutes.

- .NET tests: 2130 in total, 2056 passed, 0 failed, 74 skipped. The skipped tests are the same as in the run of `ebfa24ff`.
- Web tests: 109 unit tests and 22 browser tests passed.
- Coverage of files with Windows-only code: 1752 of 3482 lines (50%).
- The database upgrades match the code. The real data and the checkout were unchanged.

The report is in `%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence\part1-523d8699\report-1` on the owner's
machine. It is not in the repository. A later commit without the Risks section of the guides was already planned at that
time, so this commit is not named as the candidate for parts 2 to 4.

### Part 1 an eighth time, without the Risks section - PASSED

On 2026-12-23 the complete script also ran on `b010ab65244071b79d4e247406564a3df658ce30`, which leaves the Risks section out of
the project guides. It ran in `C:\ca-acceptance`, on the same machine and toolchain, from 20:21:50 to 20:26:40 UTC, and passed
on the first try. Full validation took 4.7 minutes.

- .NET tests: 2131 in total, 2057 passed, 0 failed, 74 skipped. The skipped tests are the same as in the run of `523d8699`.
- Web tests: 109 unit tests and 22 browser tests passed.
- Coverage of files with Windows-only code: 1751 of 3482 lines (50%).
- The database upgrades match the code. The real data and the checkout were unchanged.

The report is in `%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence\part1-b010ab65\report-1` on the owner's
machine. It is not in the repository.

**dave also ran part 1 on `b010ab65`**, from 20:26:41 to 20:31:23 UTC. It passed: 2131 .NET tests, 0 failed, 74 skipped,
1749 of 3482 lines (50%). dave meant to test `9bccfa59`, but Claude moved the checkout to that commit six seconds after the
run had started, without noticing the run. The report names `b010ab65`, and the build reused the programs built from
`b010ab65`, so the .NET result belongs to that commit. A copy of the report is in `part1-b010ab65-dave`, beside the others.

### Part 1 a ninth time, on the merged guide fix - PASSED

[Pull request #391](https://github.com/dvdhtzr/CodingAssistant/pull/391) moved `main` to
`9bccfa59a061ea895a2b57894390780cb1096348`. Compared with `b010ab65`, a solution file no longer counts as a project in a guide.
Claude ran the complete script on this commit in `C:\ca-acceptance`, on the same machine and toolchain, from 20:41:31 to
20:46:12 UTC. Nothing changed in the checkout during the run. It passed on the first try.
**`9bccfa59` is the new candidate for parts 2 to 4.**

- .NET tests: 2131 in total, 2057 passed, 0 failed, 74 skipped. The skipped tests are the same as in the run of `b010ab65`.
- Web tests: 109 unit tests and 22 browser tests passed.
- The database upgrades match the code. The real data and the checkout were unchanged.

The report is in `%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence\part1-9bccfa59\report-1` on the owner's
machine. It is not in the repository.

### Part 2 — one real project: PASSED on 2026-12-23, across several commits

**Five commits are involved.** The project "Restaurant Bill" was planned and its source was generated on
`7a8573ca`. Its reviews failed there. The Lead review finished on `026d5de1`, and the QA review failed there. The
QA review and the Technical Lead decision finished on `4ad1cb12`. Rounds 1 and 2 ran on `07c92646`, and round 3 on
`9bccfa59`, all on the same saved project.

The project's requirements deliberately include rules that small models often miss: strict number input, and
amounts in whole cents.

- [x] Discovery, requirements, architecture and plan each end in something the owner can approve. The saved data
  has the specification, both architecture decisions and the plan as approved, from 15:57:47 to 15:59:23 UTC on 2026-12-22.
- [x] Source generation finishes. 7 of 7 tasks completed, with one model call each, of 42 to 101 seconds.
- [x] The Lead and QA reviews finish. Both finished on the same source, after the failures described below.
- [x] A confirmed defect leads to a repair proposal, and no repair starts before the owner approves it.
- [x] After approval, the repair and its independent recheck finish. Both finished in round 1, which fixed two of its
  three findings; see "Round 1" below.
- [x] No step needed a manual fix to a file or the database. dave, 2026-12-23, 21:06 UTC: "never changed the file or
  database for restaurant bill". The failures below were fixed in CodingAssistant itself, not in the project or its data.

**Known leftovers, accepted as they are:** the list of payments starts with the smaller amount; `tests.html` cannot
report "All tests passed" because of lines 134 and 147; and the application cannot show a project as "Done", because
`BEHAVIORAL_CONTRACT_REVIEW_REQUIRED` has no button. No box in part 2 asks for "Done".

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

**Why the reviews failed, as measured.** The same requests were sent to the real local models with the
Restaurant Bill source, outside the application's data.

- Lead review, `qwen3.5:9b`: the application's own check rejected 14 of 15 first answers. The impact text was
  not accepted in 6, mostly because it was too long. 4 used a category that does not exist, 3 had the wrong
  JSON shape, and 1 quoted text that is not in the file.
- The HTTP 500 was Ollama's limit on repeated tokens. Its text is
  `prediction aborted, token repeat limit reached`. In 9 more unchanged reviews of `index.html`, 4 ended this
  way, 3 were rejected three times and 2 finished. This confirms the probable cause noted above for the kind
  of failure; the text of the two original errors was not saved.
- QA review, `qwen3.6:35b-a3b`, had not run in the application yet, but would have had trouble too: 5 of 10
  first answers were accepted, and 4 were rejected for naming a wrong criterion. One answer was cut off
  because the 8192 token context was full.

**What pull request #383 changed**

- The Lead review sends its exact answer format. An aborted, repeating answer is tried again within the three
  attempts. Ollama's error text is logged, and each rejected Lead or QA answer is saved as an activity event
  with its file, attempt and reason.
- QA can only name criteria of the approved plan and has a 16384 token context.
- **One acceptance rule changed:** an optional QA quote of code that already works is left out when it cannot be
  proven, instead of rejecting the whole answer. The number left out is saved. Quotes for findings are checked
  as strictly as before.
- The repair sends its exact answer format. The Technical Lead can no longer request a finished review of
  unchanged source again.
- The Quality & Delivery page opens with the next step and its button, and says why a review failed. The
  Engineering Floor was redesigned as well.

**Trial on a throwaway copy - NOT the owner's acceptance.** On 2026-12-22 Claude tried the fixes with the real
models on copies of the Restaurant Bill data. The rehearsal data itself was not changed. This ticks no box.

| Step | Finished | Remark |
|---|---|---|
| Full Lead review | 2 of 2 | 32 and 37 s |
| Full QA review | 5 of 5 | 53 to 109 s; 2 of 10 files needed a second attempt |
| Repair, before its fix | 2 of 3 | always three attempts |
| Repair, after its fix | 4 of 4 | first attempt, 97 to 112 s |
| Technical Lead decision, after its fix | 5 of 5 | first attempt; all reported a blocker to the Product Owner |
| Recheck | 20 of 20 | judged both repaired and unrepaired files correctly |

Then `b837bd74` ran the loop once from the page, in 294 seconds, with Claude in the owner's role: Lead review
(11 findings), QA review (7 findings), classification, approved repair of `index.html`, and recheck. QA found
a real defect: the page prints each person's position instead of the number of people who pay an amount. The
repair fixed that and changed nothing else, and the recheck marked it as addressed. No defect was planted.

Limits seen in the trial:

- Finished reviews are not always right. Several Critical Lead findings on `index.html` were wrong, and in the
  separate runs the Lead missed the real defect and QA reported it in 3 of 5 reviews. Check a finding before
  approving a repair.
- QA sometimes names a real criterion that does not fit the finding: 8 of 52.
- One of the 4 separate repairs also loosened a number check, so "12." would be accepted. Read the change
  before accepting it.
- The Technical Lead decision was not started from the page.
- Free memory went down to 0.4 GB with the QA model loaded.

The evidence is in the `part2-*` folders of `%USERPROFILE%\source\repos\CodingAssistant-acceptance-evidence`.

#### Reviews on 026d5de1, run by the owner

**Lead review: FINISHED** on 2026-12-23, from 12:33:34 to 12:34:18 UTC, after two model calls (28.5 and 14.2
seconds) without a rejected answer. It asked for changes, with 12 findings. Claude compared each one with the
saved source by reading it; nothing was run. 4 are real, 3 are debatable and 5 are wrong.

| # | Severity | Place | Claim | Verdict |
|---|---|---|---|---|
| 1 | Critical | `index.html` 151 | Script injection through the results | Wrong: only computed numbers are shown there |
| 2 | Critical | `index.html` 132 | `1e3` is accepted | Wrong: the check on line 109 rejects it |
| 3 | Major | `index.html` 89 | Looking up elements by ID; focus always goes to Bill | Debatable: the first part is harmless, the second repeats 5 |
| 4 | Major | `index.html` 109 | The number check is too loose | Wrong: same mistake as 2 |
| 5 | Major | `index.html` 165 | Focus goes to Bill even when Tip is invalid | Debatable: the rule it quotes allows the first input |
| 6 | Minor | `index.html` 71 | `step` on a text field | Debatable: no effect, but the specification asks for it |
| 7 | Critical | `tests.html` 70 | `validateInput` is not defined | Real |
| 8 | Critical | `tests.html` 98 | `calculateSplit` is not defined | Real, same cause as 7 |
| 9 | Critical | `tests.html` 108 | No element has the class `error` | Real |
| 10 | Major | `tests.html` 56 | The script needs missing functions | Real, repeats 7 and 8 |
| 11 | Major | `tests.html` 47 | Text field with `step` | Wrong: names no actual fault |
| 12 | Minor | `tests.html` 120 | Values are not reset between tests | Wrong: each test sets the values it needs |

It missed two real defects in `index.html`:

- Line 156 prints each person's position instead of the number of people who pay that amount.
- Line 132 does not round the bill to whole cents, so some totals are one cent too high. $1.10 without a tip for
  2 people gives $0.56 and $0.55, together $1.11. This was found by reading the source and checking the arithmetic
  separately. The trial above did not notice it either.

**QA review: FAILED** on 2026-12-23, from 12:34:37 to 12:35:20 UTC (07:35 local time), with
`LOCAL_MODEL_UNAVAILABLE`. The model `qwen3.6:35b-a3b` crashed while Ollama was loading it, so it never read the
project and there are no QA findings. Ollama answered HTTP 500 after 42.21 seconds. The exact errors were:

```text
CUDA error: shared object initialization failed
llama-server process no longer running: exit status 0xc0000409
```

- Probable cause, not proven: too little memory. The model needs about 21 GB. When the load began, 11.7 GiB of RAM,
  14.0 GiB of RAM and page file together, and 10.8 GiB on the graphics card were free. The same load left 0.37 GB
  of that total in the trial. Against this cause: some loads that began with less memory had succeeded. Memory was
  not measured at the moment of the crash.
- Nothing else used Ollama at that moment, and Ollama had not been restarted or updated.
- The application made one attempt and does not retry this kind of failure automatically.
- The application log now has Ollama's error text, but the page does not say that the model could not be loaded.
  It only says that CodingAssistant did not get a complete answer.

The owner then started the QA review once more, on `4ad1cb12`.

#### QA review and Technical Lead decision on 4ad1cb12, run by the owner

**QA review: FINISHED** on 2026-12-23, from 15:53:37 to 15:55:09 UTC, after two model calls (60 and 24 seconds)
without a rejected answer. It has 9 findings. One optional quote was left out because it could not be proven. When
the model began to load, 12.4 GiB of RAM was free; the lowest value was not measured. Claude compared each finding
with the saved source by reading it; nothing was run. 3 are real, 2 are debatable and 4 are wrong.

| # | Severity | File | Criterion | Claim | Verdict |
|---|---|---|---|---|---|
| 1 | Critical | `index.html` | implement-validation-logic:2 | `1e3` is accepted | Wrong: the finding itself says it is rejected |
| 2 | Major | `index.html` | implement-validation-logic:3 | 2.5 people is only rejected on Calculate | Debatable: the specification also says "upon submission" |
| 3 | Major | `index.html` | implement-accessibility-focus:1 | Errors should use `assertive` | Wrong: the plan asks for `polite` |
| 4 | Minor | `index.html` | implement-calculation-engine:1 | The calculation is not in whole cents | Real, but it quotes line 136; the cause is line 132 |
| 5 | Critical | `tests.html` | init-dom-structure:1 | The app's screen is missing | Wrong: this is the test page |
| 6 | Critical | `tests.html` | implement-validation-logic:1 | `validateInput` is not defined | Real |
| 7 | Critical | `tests.html` | implement-calculation-engine:1 | `calculateSplit` is not defined | Real |
| 8 | Major | `tests.html` | init-dom-structure:2 | No `aria-live` area | Debatable |
| 9 | Major | `tests.html` | init-dom-structure:4 | IDs differ from the app | Wrong: same reason as 5 |

Of the two defects in `index.html` that the Lead review missed, finding 4 covers the cents only in part. No review
found that line 156 prints a position instead of the number of people.

**Escalation: the Technical Lead decision FINISHED and saved a fix plan.** This was read from a read-only copy of the
database.

- 16:19:01 UTC: dave proposed a delegation policy with all six operations. It was never approved and was replaced.
- 16:21:15 UTC: dave approved revision 2, with only SendMessage, ScheduleWork, ReviewCode and ReviewAcceptance.
- 16:21:27 UTC: dave started the session.
- 16:24:15 to 16:24:25 UTC: the decision ran, with one accepted answer from `qwen3.5:9b`. It is `BlockerRaised`, to the
  Product Owner.
- 16:24:25 UTC: the application saved the fix plan from the Lead review, with 12 findings (`EscalationFixPlanSaved`).
  The policy does not include writing source or requesting a repair, and no repair started.

The decision's text repeats a wrong Lead finding: it says that `index.html` has an injection problem.

**State when dave closed the application at 16:44 UTC:** no finding was classified, and there was no repair. dave had asked
for a clearer page, which led to pull request #390. The next step was to decide on the 12 findings of the saved
plan, on `07c92646`.

#### Round 1 on 07c92646, run by the owner

All times are UTC on 2026-12-23.

- 17:22:57: dave saved the decisions on the 12 findings: "Fix it" for 7, 8 and 9, "Not a problem" for the others.
- 17:23:07 to 17:24:46: the approved repair of `tests.html` ran, with one accepted answer from `qwen2.5-coder:14b`.
- 17:24:55 to 17:25:07: the recheck ran, with one accepted answer from `qwen3.5:9b`. 7 and 9 were called addressed,
  8 was not.
- 17:27:27 to 17:28:02: a new Lead review of the repaired source ran. It has 11 findings.

Claude compared the files by reading them; nothing was run. `index.html` is byte for byte the same.

| # | Recheck | What the source shows |
|---|---|---|
| 7 | Addressed | Fixed: `validateInput` now exists (lines 63 to 82) |
| 8 | Not addressed | Fixed: `calculateSplit` now exists (lines 84 to 100). The quoted line `if (validateInput()) {` rightly stayed |
| 9 | Addressed | **Not fixed.** Line 147 now wants exactly 3 elements with `aria-live="polite"`, and the file has none, so the check still always fails |

- **The recheck was wrong on 8 and 9.** On 8 the model was not asked: a finding counts as open while its quoted line is
  still in the file. On 9 the quoted line was gone, and the model accepted the replacement.
- **"Round 1 did not make progress" is misleading** when the repair was right and only the quoted line stays. That
  is what happened with 8. The rule was not changed.
- The repair also corrected three reversed checks (now lines 109, 117 and 127), which no finding had named. Before, a
  correctly rejected input was reported as a failed test.
- The new `calculateSplit` copies the cents defect of `index.html`: line 85 does not round to whole cents.
- The page never reaches "All tests passed", because of line 147. (Found after round 2: line 134 also prevents it,
  and comes first. See "Round 2".)

**The new Lead review:** 2 findings are real, 1 is real but badly explained, 1 is debatable and 7 are wrong.

| # | Severity | Place | Claim | Verdict |
|---|---|---|---|---|
| 1 | Critical | `index.html` 151 | Script injection | Wrong: only computed numbers are shown there |
| 2 | Critical | `index.html` 109 | `1e3` is accepted | Wrong: the pattern rejects it |
| 3 | Major | `index.html` 132 | Cents are not exact | Real, with a partly wrong reason; its remedy names the right rounding |
| 4 | Major | `index.html` 165 | Focus always goes to Bill | Debatable: the plan allows the first input |
| 5 | Major | `index.html` 173 | Enter key handling is incomplete | Wrong: it says itself that it works |
| 6 | Minor | `index.html` 105 | Empty input needs its own check | Wrong: the pattern already rejects it |
| 7 | Critical | `tests.html` 68 | `1e3` and `.5` are accepted | Wrong: both are rejected; its remedy would accept empty text |
| 8 | Critical | `tests.html` 147 | No `aria-live` element for the check | Real |
| 9 | Major | `tests.html` 77 | `2.5` people may pass | Wrong: the pattern rejects it |
| 10 | Major | `tests.html` 85 | `1e3` may reach the calculation | Wrong: line 71 stops it. The rounding defect on this line is not named |
| 11 | Minor | `tests.html` 147 | A fixed count of 3 is wrong | Real, same line as 8 |

Of the two known defects in `index.html`, finding 3 covers the rounding on line 132. Line 156, which prints a position
instead of the number of people, is still not covered by any review. The specification asks for it (AC-04), but no
acceptance criterion of the approved plan names it.

Rounds 2 and 3 were then clicked through on throwaway copies with scripted model replies. That does not count for part 2.
Two more observations: the "different approach" that the page promises after a round without progress is only a label, no
model is told about it; and the owner's reasons are saved but not sent to the repair model.

#### Round 2 on 07c92646, run by the owner

All times are UTC on 2026-12-23.

- dave chose "Fix it" for findings 3, 8 and 11 and "Not a problem" for the other 8.
- 17:50:10 to 17:54:01: the approved repair of `index.html` and `tests.html` ran, with one accepted answer.
- 17:56:32 to 17:56:53: the recheck ran, with two accepted answers. One more model call was stopped and repeated. The page said
  "1 of 11 findings is still open after it".

Claude compared the files by reading them; no generated code was run. Three lines changed.

| # | Recheck | What the source shows |
|---|---|---|
| 3 | Addressed | Fixed: `index.html` line 132 now rounds to whole cents |
| 8 | Not addressed | Not fixed: `tests.html` still has no `aria-live` element |
| 11 | Addressed | Fixed: line 147 now asks for at least one element instead of exactly 3 |

- The recheck was right about all three.
- The repair also rounded the cents on line 85 of `tests.html`, which no finding had asked for. That is correct.
- By recalculating the formula: every bill from $0.01 to $1,000.00 becomes the right number of cents, and in about 6 million
  combinations the shares always add up to the total. In 289 of them the tip on line 136 differs by one cent from the exact
  result, for example 64.6% of $2.50.
- Still wrong in `index.html`: line 156 prints a position instead of the number of people. It also leaves out the "$" sign.
- `tests.html` still cannot reach "All tests passed", for two reasons. Line 134 enters 105 dollars but expects shares of 53
  and 52 cents; the right input is 1.05. After that, line 147 fails because the element is missing. Claude had missed
  line 134 in the comparison after round 1. No review has reported it.

**QA review of the repaired source: FINISHED**, from 18:06:15 to 18:07:55 UTC, after three model calls. The first answer
for `index.html` was rejected because a quote was not in the file (`QA_PRIMARY_EVIDENCE`). It has 7 findings. 1 is real, 1 is
real but useless, 1 is debatable and 4 are wrong.

| # | Severity | Place | Claim | Verdict |
|---|---|---|---|---|
| 1 | Critical | `index.html` 109 | `1e3` is accepted | Wrong: the pattern rejects it |
| 2 | Major | `index.html` 132 | The tip is not calculated in whole numbers | Real only for the rare cent on line 136. It quotes line 132, which is now right, and its remedy is the code that is already there |
| 3 | Major | `index.html` 111 | 2.5 people may pass | Wrong: the finding itself says that the pattern rejects it |
| 4 | Minor | `index.html` 72 | Errors should be linked with `aria-describedby` | Debatable: not required by the specification. Its second claim, stale results, is wrong: line 103 clears them |
| 5 | Critical | `tests.html` 47 | The app's screen is missing | Wrong: this is the test page |
| 6 | Critical | `tests.html` 53 | No `aria-live` element | Real for the test page's own check; the same as finding 8 of round 2 |
| 7 | Critical | `tests.html` 89 | The calculation is not part of the app | Wrong: the app is `index.html` |

It did not report line 156 of `index.html` or line 134 of `tests.html`. No finding of this list was decided, because dave
ran the QA review again. Each new QA review replaces the list on the page; the older ones stay in the database.

**Second QA review of the same source: FINISHED**, from 18:13:35 to 18:14:50 UTC, with two accepted answers. It has 8 findings:
4 for `index.html` and 4 for `tests.html`. It did not report line 156 or line 134 either. It was replaced before any decision.

**Third QA review of the same source: FINISHED**, from 18:16:06 to 18:17:02 UTC, with two accepted answers. One piece of
evidence for `index.html` was left out by the application (`QaReviewEvidenceLeftOut`). It has 8 findings. **It reports line 156.**

| # | Severity | Place | Claim | Verdict |
|---|---|---|---|---|
| 1 | Critical | `index.html` 109 | `1e3` may be accepted | Wrong: the finding itself says that the pattern rejects it |
| 2 | Major | `index.html` 72 | Errors need `role="alert"` | Debatable: they already have `aria-live="polite"` |
| 3 | Major | `index.html` 136 | The tip is not calculated in whole numbers | Real, but rare. Of its two remedies only the first is right, see below |
| 4 | Minor | `index.html` 156 | People are listed one by one instead of "$12.35 x 3" | Real: the known defect, although marked Minor |
| 5 | Critical | `tests.html` | The app's input fields are missing | Wrong: this is the test page |
| 6 | Critical | `tests.html` | The "Calculate" button is missing | Wrong: it is in `index.html` |
| 7 | Critical | `tests.html` | Error messages are not shown at the fields | Wrong: they are in `index.html` |
| 8 | Critical | `tests.html` 85 | The calculation is not part of the app | Wrong: it is in `index.html` |

- **The remedies of finding 3**, recalculated for about 6 million combinations: the tip is one cent off in 289 of them now, in
  none with the percentage in whole hundredths, and in 25,851 with `toFixed`.
- **"Stopped" may come although the repair is right.** The application does not count Minor findings as progress. By
  calculation from the code and the saved data, a round 3 that repairs only finding 4 would end that way. The trial below
  confirmed it.
- No finding of this list is decided.

**Backup before the next version:** dave closed the application cleanly at about 19:16 UTC. Claude then copied the whole data
folder to `CodingAssistant-Backups\CodingAssistant-Rehearsal-20261223-141627` in dave's user folder. All 4 files are identical
to the originals, the database check is ok, and the last migration is `20261222040056_JobNextStep`.

**Trial of round 3 on 9bccfa59, on throwaway copies with scripted model replies.** It does not count for part 2.

- **Upgrade:** the application first copied the database to `data\backups`, and that copy has the same contents as the
  original. After the migration `ProjectGuides`, every table has the same rows as before, plus the new empty table
  `project_guides` and one more line in the migration history. The integrity check is ok.
- **Findings 3 and 4 as "Fix it":** the repair changed only `index.html`. After the check the page said "Round 3 has been
  rechecked. Every finding it looked at is addressed."
- **Only finding 4 as "Fix it":** the repair and the check went the same way, but the page said "Stopped: a second approach
  did not get further than the first. Every finding it looked at is addressed." New reviews could still be started, and after
  one the message was gone. So "Stopped" is misleading here, and it does not block the next step.

#### Round 3 on 9bccfa59, run by the owner

All times are UTC on 2026-12-23.

- 20:53:03: the application copied the database to `data\backups` before the upgrade, and then started.
- 20:55:16: dave saved the decisions on the 8 findings of the third QA review: "Fix it" for 3 and 4, "Not a problem" for the
  other 6.
- 20:55:35 to 20:57:37: the approved repair of `index.html` ran, with one accepted answer from `qwen2.5-coder:14b`.
- 20:59:24 to 21:00:04: the check ran, with one accepted answer from `qwen3.6:35b-a3b`. It called both findings addressed.

Claude compared the files by reading them; no generated code was run. Only `index.html` changed.

| # | Check | What the source shows |
|---|---|---|
| 3 | Addressed | Fixed: the tip percentage is now in whole hundredths (lines 133 and 136) |
| 4 | Addressed | Fixed: line 162 prints how many people pay each amount, with the "$" sign |

- The check was right about both.
- By recalculating the formulas with separate code: in 8.7 million combinations no tip was off by a cent, and the shares
  always added up to the total.
- **One small flaw is new:** the list now starts with the smaller amount, for example "$12.34 x 2, $12.35 x 3". AC-04 wants the
  larger one first. The cause is line 161, where JavaScript sorts whole-number keys from small to large.
- Still open in `tests.html`: line 134 has the wrong amount, and the element that line 147 looks for is missing.

Round 3 was clicked through on a throwaway copy with scripted model replies, starting from this state. That does not count for
part 2.

Before this trial, milestone B's repair loop had only ever run against scripted model replies. If the reviews
find no defect, plant one, as the checklist directs: a part 2 that never triggers an escalation leaves the
least-proven behaviour in the application still unproven.

### Part 3 — restart during a long run: PASSED on 9bccfa59, run by the owner

All times are UTC on 2026-12-23. The long run was the Lead review of the round 3 source. Claude read the saved data and the
Windows PowerShell event log.

- [x] The application starts, and the job shows as interrupted instead of running. The review began at 21:02:54. Ctrl+C
  stopped it at 21:03:09 during its first model call, and it was saved as `Interrupted`. After the restart the page said "Run
  the Lead review again" and "The last attempt was stopped."
- [x] Nothing started again by itself. The restarted application opened its database at about 21:03:36. No job or event
  followed until dave started the review at 21:05:18.
- [x] The step can be resumed or started again from the page. The second review succeeded at 21:05:55, with two accepted
  model answers. There is one interrupted and one finished review, and the database check is ok.
- [x] A second copy refuses to start on the same data directory, and the running job continues. The second `Start` command
  began at 21:05:23, while the review was running. It said "CodingAssistant is already running with this data directory. This
  copy will close and running work is not affected." The review was not disturbed.

**The new Lead findings** (6 on `index.html`, 6 on `tests.html`) do not change the result of part 2:

- The serious ones are wrong: the page only puts calculated numbers into `innerHTML`, and the input rules already reject
  `1e3`, `+5` and `-5`. The page also returns the focus to the first input, as the plan's acceptance criterion allows.
- The proposed change to line 133 would bring back the rounding fault of finding 3. Only its remark about the misleading
  comment is right.
- Two remarks are fair but small: `tests.html` tests few invalid inputs, and it only checks that an `aria-live` element exists.

No decision was made on them.

### Part 4 — upgrade, reset and restore, on a copy: PASSED on 9bccfa59, run by the owner

All times are UTC on 2026-12-23. dave ran `CopyLive`, `Save` and `Restore` on a copy of the real data. Claude compared counts and
checksums per table and project, from private copies that were deleted afterwards. The real data has one project, so dave
created a second one in the copy before `Save`.

- [x] Existing projects open and look right. dave, 21:26: "yup. works like gangbusters". All records of the project were in the
  copy, and the database check was ok.
- [x] A database change leaves a copy in `data\backups` from before the upgrade. Two migrations ran on the first start. They
  added one empty table and one empty column. The backup of 21:24:25 has the same contents as the real data.
- [x] The page asks for a typed confirmation first. The confirmation text contains the scope and the project.
- [x] Source, reviews and repairs of that project are gone; its plan and activity history remain. The reset with the scope
  Software Engineering ran at 21:30:07. It removed the 3 source files, their run and its job. This project had no reviews or
  repairs; their removal was only seen in the trial below.
- [x] The other project did not change, and source generation can be started again. dave, 21:30: "it works". The saved data has
  the approved plan and no job or run in the way. The generation itself was not started.
- [x] After `Restore`, the project is as it was before the reset. dave, 21:32: "code is there". `Restore` ran at 21:31:01. The data matched the saved copy,
  except for one unapproved team preview from 21:31:42, after the restart. The page creates it when "Show what I would allow"
  is pressed.

The files of the real data had the same checksums before and after.

**Easy to miss:** the reset list starts on "QA / Quality". dave's first two resets (21:27:35 and 21:28:50) ran with that scope
and removed nothing, because the project had no reviews. The page did not say so, and the reset looked finished.

**Trial by Claude on 2026-12-23, on a throwaway copy of the "Restaurant Bill" backup.** It does not count for part 4,
because part 4 needs dave's real projects. It used 9bccfa59 on another port with a scripted stand-in for Ollama, and `Save`
and `Restore` from a copy of the script with another folder and port check. `CopyLive` was not run.

- The upgrade added one empty table, changed no other data, and left a copy in `data\backups`.
- The reset button stayed off until the confirmation text was typed. The reset removed the source, reviews, repairs and jobs of
  that project. Its specification, architecture and plan and a second project were unchanged, its activity history gained one
  entry, and the page offered "Write the code" again.
- After `Restore`, every table was identical to the saved copy, and the project opened as before.
- In Git Bash the script stops with "Could not identify the current Windows user", because Git Bash has its own `whoami`. An
  empty `saved` folder is then left behind, and `Restore` moves the current data aside before it notices. Nothing is lost. In
  a PowerShell window started from Windows this does not happen.

### Outcome

**All four parts of the Windows acceptance passed for `9bccfa59` on 2026-12-23.** That commit was still the head of `main` at
the end. Weak points of this result:

- Part 2 used one project across five commits. On `9bccfa59` itself, only repair round 3, its check and the last Lead review ran
  with real models. The planning, the source generation and the last completed QA reviews ran on earlier commits.
- On `9bccfa59`, Claude ran part 1. dave's own passing run was on `b010ab65`.
- The project with real data had no reviews or repairs, so the reset removed those only in the trial with the
  "Restaurant Bill" copy. After the reset, source generation was offered but not started.
- The reset list starts on "QA / Quality", and the page does not say when a reset removes nothing.
- The application cannot show a project as "Done": `BEHAVIORAL_CONTRACT_REVIEW_REQUIRED` has no button.
- The generated program was never run. Its payment list starts with the smaller amount, and its test page cannot pass.
