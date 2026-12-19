# CodingAssistant

CodingAssistant is a local-first .NET 10 and React/TypeScript Mission Control application for guided software engineering workflows.

The repository now has one active application path at the repository root. The former `` implementation was the successor application; it has been consolidated into the root solution and is no longer a separate product or runtime.

## Safety boundaries

- Inference remains local-only through the configured Ollama endpoint.
- Production execution remains disabled.
- Source generation remains source-only and never implies a verified build or runtime.
- Owner approvals, exact project/run/plan/specification/source bindings, authorization checks, idempotency, and durable evidence remain mandatory.
- Product Owner is the sole explicit coordination hub; spokes do not communicate directly.
- Host orchestration records are evidence, not unrestricted peer chat.

## Run locally

From the repository root:

```powershell
dotnet run --project src/CodingAssistant.Host
```

The consolidated host listens on `http://127.0.0.1:5099` by default. It keeps its private local database under `%LOCALAPPDATA%\CodingAssistant` and does not open the retired v1 database.

The Windows launcher is `Start-CodingAssistant.cmd`. Stop an existing development server before starting another instance.

## Validate locally

```powershell
dotnet build CodingAssistant.slnx
dotnet format CodingAssistant.slnx --verify-no-changes
dotnet test --solution CodingAssistant.slnx
Push-Location src/CodingAssistant.Web
npm ci
npm test
npm run build
Pop-Location
```

The repository-owned Windows validation workflow is `Test-CodingAssistant.ps1 -Full`. The browser suite requires the repository's Playwright Chromium fixture.

## Architecture and roadmap

- [Architecture](docs/ARCHITECTURE.md)
- [Implementation plan](docs/IMPLEMENTATION_PLAN.md)
- [UX redesign roadmap](docs/UX_REDESIGN_ROADMAP.md)
- [Security](docs/SECURITY.md)
- [Local validation](docs/LOCAL_VALIDATION.md)

No merge into `main`, hosted CI, deployment, or production execution is implied by local development work.
