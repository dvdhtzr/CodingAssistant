# Windows acceptance

Milestone F: prove the whole product on the owner's Windows machine. Part 1 is one script. Parts 2 to 4 need a person and real models.

Nothing here uses your real data, except one step that copies it. Everything runs from its own checkout, so your usual one stays as it is.

## Before you start

- Close CodingAssistant.
- You need Git, the .NET 10 SDK, Node.js 22 or later, and Ollama with the [default models](../README.md#first-start).
- Clone the branch to accept into a new folder. To test a stack of pull requests before merging any of them, use the branch of the last one, because it contains all the others. After merging, use `main`. The line ending setting matters: the Windows build fails without it.

```powershell
$branch = 'claude/project-thread-19v4sl-missing-results'
git clone -c core.autocrlf=true --branch $branch https://github.com/dvdhtzr/CodingAssistant.git C:\ca-acceptance
cd C:\ca-acceptance
```

To test a later branch in the same folder, close CodingAssistant and run `git fetch`, then `git checkout --detach origin/<branch>`.

## 1. Automatic checks

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\Test-WindowsAcceptance.ps1
```

This runs the full validation, checks that the database upgrades match the code, and measures how much of the Windows-only code the tests reach. It uses no model.

- [ ] It ends with `WINDOWS ACCEPTANCE: PASSED`.

If it ends with `FAILED`, the lines above say which step. The last line names the report folder. `summary.txt` in that folder has the result, the failed tests, any test project that stopped without results, and the coverage of each file with Windows-only code. `log.txt` has everything else. Coverage has no pass mark yet, because this code has never been measured on Windows. The first result becomes the baseline.

## 2. One real project

```powershell
.\scripts\windows\Start-Rehearsal.ps1 -Action Start
```

If PowerShell refuses to run the script, put `powershell.exe -NoProfile -ExecutionPolicy Bypass -File` in front of it.

Open `http://127.0.0.1:5199` and create a small project. The rehearsal keeps its data in `%LOCALAPPDATA%\CodingAssistant-Rehearsal`.

- [ ] Discovery, requirements, architecture and plan each end in something you can approve.
- [ ] Source generation finishes.
- [ ] The Lead and QA reviews finish. If they find no defect, ask for one: put a requirement in the next project that small models often miss, such as rejecting invalid input with a clear message.
- [ ] A confirmed defect leads to a repair proposal, and no repair starts before you approve it.
- [ ] After your approval, the repair and its independent recheck finish.
- [ ] No step needed a manual fix to a file or the database.

## 3. Restart during a long run

Start source generation or a review, then press Ctrl+C in the PowerShell window while the model is working. Answer `Y` if Windows asks whether to end the batch job. Then run the `Start` command again.

- [ ] The application starts, and the job shows as interrupted instead of running.
- [ ] Nothing started again by itself.
- [ ] You can resume or start the step again from the page.
- [ ] While it is running, the same `Start` command in a second window says that CodingAssistant is already running with this data directory, and the running job continues.

## 4. Upgrade, reset and restore, on a copy

Stop the application. Part 2 left data in the rehearsal folder, so rename that folder first. Then copy your real data:

```powershell
Rename-Item $env:LOCALAPPDATA\CodingAssistant-Rehearsal CodingAssistant-Rehearsal-new-project
.\scripts\windows\Start-Rehearsal.ps1 -Action CopyLive
.\scripts\windows\Start-Rehearsal.ps1 -Action Start
```

- [ ] Your existing projects open and look right.
- [ ] If the new version changed the database, `CodingAssistant-Rehearsal\data\backups` has a new copy from before the upgrade.

Stop the application, then save the copy and start again:

```powershell
.\scripts\windows\Start-Rehearsal.ps1 -Action Save
.\scripts\windows\Start-Rehearsal.ps1 -Action Start
```

In one project choose **Reset workflow**, with the scope **Software Engineering**.

- [ ] The page asks you to type a confirmation first.
- [ ] Source, reviews and repairs of that project are gone. Its plan and activity history are still there.
- [ ] Your other projects did not change, and you can start source generation again.

Stop the application, then put the saved copy back:

```powershell
.\scripts\windows\Start-Rehearsal.ps1 -Action Restore
.\scripts\windows\Start-Rehearsal.ps1 -Action Start
```

- [ ] The project is as it was before the reset.

Approvals in a restored copy are history, not new permission. See [privacy and retention](PRIVACY_AND_RETENTION.md).

## Finish

Report the commit, `summary.txt`, and every box you could not tick. The result becomes the new baseline in [current status](CURRENT_HANDOFF.md).

The copy of your real data is as private as the original. When you no longer need it, stop the application and delete the folders `CodingAssistant-Rehearsal` and `CodingAssistant-Rehearsal-new-project` in `%LOCALAPPDATA%`, and the checkout `C:\ca-acceptance`.
