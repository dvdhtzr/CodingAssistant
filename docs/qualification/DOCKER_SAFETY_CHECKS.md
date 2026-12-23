# Docker safety checks

`scripts/windows/Test-DockerSafety.ps1` repeats every Docker check for simple web projects in one run. The results belong to the exact Docker and Node.js programs they ran with, so run it again after either one is updated.

It uses hand-written samples only. It never runs generated code, downloads nothing and does not open the [execution gate](../EXECUTION_PROMOTION_REQUIREMENTS.md).

## Run it

1. Start Docker Desktop and wait until it is ready. The image `mcr.microsoft.com/playwright:v1.65.1-noble-amd64` must already be on the computer.
2. Close other heavy programs, and let no local model work during the run.
3. From a clean checkout:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\Test-DockerSafety.ps1
```

The last lines must include `DOCKER SAFETY: PASSED`. The report folder holds `summary.txt` and the full log. Each check also saves its own evidence in `%LOCALAPPDATA%\CodingAssistant\qualifications`, as before.

When every check passes, the script saves `%LOCALAPPDATA%\CodingAssistant\docker-safety.json`. CodingAssistant refuses to [test a project in Docker](SIMPLE_WEB_TEST_LISTS.md) without this file, or when Docker, Node.js or a script in `tools/m4` changed after it was saved. A new run of the script removes the file first. The file allows nothing by itself.

## What it covers

- The container has no network, no Windows folders, no administrator rights and no access to Docker itself, and the ten escape attempts fail.
- The browser's own protection works inside the container.
- The good sample passes, and the broken and cheating samples are rejected.
- Any simple web project can be tested with a [list of steps](SIMPLE_WEB_TEST_LISTS.md), shown with a bill page and eight broken or cheating copies of it.
- Cancelling and crashing leave no container behind.
- How much memory Docker's Linux system takes, read after each check.

It does not cover the Windows Job Object checks of the native pilot, which are .NET tests with their own settings.

## Samples through the application

After the script passed, this owner-only test sends four samples through CodingAssistant's own path to the real container, stops a run half-way, and shows that one changed character is refused:

```powershell
$env:CA_WEB_TESTS_DOCKER='1'; dotnet test --project tests\CodingAssistant.Host.Tests --filter-class '*WebTestDockerTests'
```

## Latest result

Passed on 2026-12-23 for commit `4b0b6ad0`, in about seven minutes. All 14 checks passed, all ten escape attempts were blocked, and no container was left.

- Docker engine 29.10.2 (`docker.exe` SHA-256 `4726a71db9216b18ca4b7608dfcd49b9ef403c2f1c15e6f576d4c4a2db2bac1e`)
- Node.js 26.13.0 (`node.exe` SHA-256 `14319838b3f355e0398c13569a90270bce4fc68f25189f58c59b03dadae0e6d5`)
- Image digest `sha256:766137e2d9caad4744187e53cdc89320ba6f2eb57cff097374020944b44dd0a9`
- Highest memory use seen for Docker's Linux system: 3.4 GB, and 6.7 GB in an earlier run the same day. That is the whole system, not one container, which is limited to 2 GB.
