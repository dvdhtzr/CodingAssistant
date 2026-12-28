# Local validation

Validate on your own machine before a merge. The checks use trusted fixtures only. They need no Ollama and never run generated code.

You need the .NET 10 SDK and Node.js 22 or later. Stop the application first, because the build replaces its files.

## Windows

```powershell
.\Test-CodingAssistant.ps1 -Full
```

| Command | What it runs |
|---|---|
| `Test-CodingAssistant.ps1` | .NET build, format check and tests, then the frontend lint, format check, unit tests and build. The frontend packages must already be installed. |
| `Test-CodingAssistant.ps1 -Full` | All of that, after a clean `npm ci`, plus the browser tests. |

Add `-ReportDirectory <existing folder>` to also save the .NET test results and their coverage there. The tests still run once.

To accept a release on Windows, use the [Windows acceptance](WINDOWS_ACCEPTANCE.md) checklist, which includes all of this.

The script stops at the first failure and names the step. It ends with `CODINGASSISTANT CONSOLIDATED VALIDATION: PASSED` only when every step passed.

The browser tests need Chromium once: run `npx playwright install chromium` in `src/CodingAssistant.Web`.

If PowerShell refuses to run the script, allow it for that one process and leave the machine policy alone:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Test-CodingAssistant.ps1 -Full
```

## SonarQube Cloud

The repository does not start hosted workflows automatically. To run an owner-started local
analysis for the clean `main` checkout, install the scanner once, set the token only in the
current PowerShell process, and run:

```powershell
dotnet tool install --global dotnet-sonarscanner
$env:SONAR_TOKEN = '<token from SonarQube Cloud>'
.\scripts\windows\Invoke-SonarQubeScan.ps1
Remove-Item Env:SONAR_TOKEN
```

The script builds the solution inside the scanner, excludes `archive/**`, waits for the quality
gate, and refuses to run away from a clean `main` checkout. Never commit the token or put it in a
PowerShell script.

For the local Docker instance, use the repeatable helper instead:

```powershell
.\scripts\windows\Invoke-LocalSonarQubeScan.ps1
```

It starts or reuses `codingassistant-sonarqube`, waits for `http://localhost:9000` to report `UP`,
and stores the first scanner token as a Windows-user-encrypted file under `%LOCALAPPDATA%`. On the
first run it asks for the local administrator login and password, generates the scanner token
through the local Web API, and never prints or stores the token in the repository. Use
`-ResetToken` to generate a replacement token if the protected file is removed or invalid.

## Linux and macOS

Run the commands under "Validate locally" in the [README](../README.md).

## Coverage floors

`tools/coverage/floors.json` holds the lowest line coverage each project may have, set just below the level of 2026-12-22. Code that deletes or migrates data has a floor of its own, 94% for every file that runs on Linux. The check reads a report and runs no tests:

```
dotnet tool restore
dotnet tool run dotnet-coverage collect --output-format cobertura --output coverage.cobertura.xml -- dotnet test --solution CodingAssistant.slnx
node tools/coverage/check-floors.mjs coverage.cobertura.xml
```

The floors were measured on Linux. The Windows script saves the report with `-ReportDirectory` but does not check it, because Windows runs different code. Raise a floor when coverage rises. Lower one only with a reason in the same change, and put a new file that deletes data on the list.

## What a pass means

- Report the exact commit you tested, and whether the working tree was clean.
- Some tests are skipped unless a real model, Docker or Windows is available. A skipped test proves nothing.
- A pass on one operating system says nothing about the other.
- A pass does not permit execution of generated code. See [execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md).

## Merging

Merging into `main` needs the owner's explicit approval and a full pass on the exact commit. If `main` moved, update the branch and validate again.

Testing happens on the owner's computer. GitHub checks nothing by itself. Two workflows can still be started by hand, but only when the owner asks for it:

- `pull-request.yml` checks one branch on Linux: build, formatting, backend tests with the coverage floors, the database model, the API types, and the frontend lint, formatting, tests and build.
- `m0-tests.yml` runs the full set on Linux and Windows, with the browser tests.
