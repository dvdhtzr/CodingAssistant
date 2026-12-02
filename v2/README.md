# CodingAssistant v2

The v2 rewrite of CodingAssistant, developed in this `v2/` folder on `main`. v1 (repository root)
stays the working product until cutover.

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
dotnet run --project src/CodingAssistant.Host
```

On Windows, v2 creates a DPAPI-protected owner token in its data directory on first start, as v1
does (separate from v1's token). Elsewhere, set `CodingAssistant__OwnerToken` to 64 lowercase hex
characters. Optional settings: `CodingAssistant__InferenceCapacity` (1–4) and
`CodingAssistant__Models__Interview`, `__Coder` and `__Reviewer` for the default models.

## Database migrations

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --output-dir Persistence/Migrations
```

Review every generated migration before committing. The app applies pending migrations at startup,
before it accepts requests.
