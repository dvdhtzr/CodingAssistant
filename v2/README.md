# CodingAssistant v2

The v2 rewrite of CodingAssistant, built on the long-lived `rewrite/v2` branch. v1 (repository
root) stays the working product until cutover.

- Design: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) (ADR V2-001, approved 2026-12-02)
- Progress: [docs/SLICES.md](docs/SLICES.md)
- v1 endpoint coverage: [docs/PARITY.md](docs/PARITY.md)
- Logging rules: [docs/LOGGING.md](docs/LOGGING.md)

## Build and test

Requires the .NET 10 SDK. From this `v2` folder:

```powershell
dotnet build CodingAssistant.slnx
dotnet test --solution CodingAssistant.slnx
dotnet format CodingAssistant.slnx --verify-no-changes
```

Formatting and analyzer findings fail the build. Budgets: clean build ≤ 60 s, no-op build ≤ 10 s.

## Run

v2 runs beside v1: it listens on `http://127.0.0.1:5099` (v1 uses 5098) and keeps its own
database, `codingassistant-v2.db`, in `%LOCALAPPDATA%\CodingAssistant\v2`. It never opens the v1
database. Code execution is not available in v2.

```powershell
$env:CodingAssistant__OwnerToken = -join ((1..32) | ForEach-Object { '{0:x2}' -f (Get-Random -Maximum 256) })
dotnet run --project src/CodingAssistant.Host
```

The owner token must be 64 lowercase hex characters. Windows credential storage (DPAPI), as in
v1, arrives in slice V1. Until then, the token comes from configuration.

## Database migrations

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --output-dir Persistence/Migrations
```

Review every generated migration before committing. The app applies pending migrations at startup,
before it accepts requests.
