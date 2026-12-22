# Local validation

Validate on your own machine before a merge. The checks use trusted fixtures only. They need no Ollama and never run generated code.

You need the .NET 10 SDK and Node.js 22 or later. Stop the application first, because the build replaces its files.

## Windows

```powershell
.\Test-CodingAssistant.ps1 -Full
```

| Command | What it runs |
|---|---|
| `Test-CodingAssistant.ps1` | .NET build, format check and tests, then the frontend unit tests and build. The frontend packages must already be installed. |
| `Test-CodingAssistant.ps1 -Full` | All of that, after a clean `npm ci`, plus the browser tests. |

Add `-ReportDirectory <existing folder>` to also save the .NET test results and their coverage there. The tests still run once.

To accept a release on Windows, use the [Windows acceptance](WINDOWS_ACCEPTANCE.md) checklist, which includes all of this.

The script stops at the first failure and names the step. It ends with `CODINGASSISTANT CONSOLIDATED VALIDATION: PASSED` only when every step passed.

The browser tests need Chromium once: run `npx playwright install chromium` in `src/CodingAssistant.Web`.

If PowerShell refuses to run the script, allow it for that one process and leave the machine policy alone:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Test-CodingAssistant.ps1 -Full
```

## Linux and macOS

Run the commands under "Validate locally" in the [README](../README.md).

## What a pass means

- Report the exact commit you tested, and whether the working tree was clean.
- Some tests are skipped unless a real model, Docker or Windows is available. A skipped test proves nothing.
- A pass on one operating system says nothing about the other.
- A pass does not permit execution of generated code. See [execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md).

## Merging

Merging into `main` needs the owner's explicit approval and a full pass on the exact commit. If `main` moved, update the branch and validate again.

GitHub runs its checks after a push to `main`, not on open pull requests. Look at that run after every merge. Do not start hosted runs by hand without a reason.
