# CodingAssistant

CodingAssistant is a local-first .NET 10 and React/TypeScript Mission Control application for guided software engineering workflows.

You describe an idea. A team of agents, each with a fixed role, turns it into a specification, an architecture, a plan, source code and an independent review. You approve each step. Every model runs on your own machine through Ollama.

The application writes source code but does not build or run it. See [current status](docs/CURRENT_HANDOFF.md) for what works today.

## Safety boundaries

- Inference remains local-only through the configured Ollama endpoint.
- Production execution remains disabled.
- Source generation remains source-only and never implies a verified build or runtime.
- Owner approvals, exact project/run/plan/specification/source bindings, authorization checks, idempotency, and durable evidence remain mandatory.
- Product Owner is the sole explicit coordination hub; spokes do not communicate directly.
- Host orchestration records are evidence, not unrestricted peer chat.

## Run locally

You need the .NET 10 SDK, Node.js 22 or later, and Ollama. On Windows, start `Start-CodingAssistant.cmd`. On Linux or macOS, run `bash start.sh`. The launcher builds the frontend when it is missing or out of date, then starts the host.

The consolidated host listens on `http://127.0.0.1:5099` by default. It keeps its private local database under `%LOCALAPPDATA%\CodingAssistant` and does not open the retired v1 database.

One model request may take up to 30 minutes, which leaves time for a large model to load. To change it, set the environment variable `CodingAssistant__ModelTimeoutMinutes` to a whole number from 1 to 55 before starting. The queue always waits five minutes longer than that.

To start the host without the launcher, build the frontend first with `npm ci` and `npm run build` in `src/CodingAssistant.Web`, then run `dotnet run --project src/CodingAssistant.Host` from the repository root.

## First start

**Models.** The default roles use two models. Get them before you start a project:

```
ollama pull qwen3.5:9b
ollama pull qwen2.5-coder:14b
```

To use other installed models, set the grouped defaults `CodingAssistant__Models__Interview`,
`CodingAssistant__Models__Coder`, `CodingAssistant__Models__Reviewer` or `CodingAssistant__Models__Qa`
before starting. For independent role swaps, the role-specific settings take precedence:
`CodingAssistant__Models__ProductOwner`, `CodingAssistant__Models__SolutionArchitect`,
`CodingAssistant__Models__TechnicalLead`, `CodingAssistant__Models__SoftwareEngineer`,
`CodingAssistant__Models__LeadSoftwareEngineer` and `CodingAssistant__Models__QaEngineer`.
Every selected model must already be installed in local Ollama; the host never pulls or substitutes one.

**Signing in on Windows.** Open the address above. The browser signs in by itself.

**Signing in on Linux or macOS.** Choose an owner token before the first start and enter the same token in the browser. It must be 64 lowercase hexadecimal characters. Treat it as a password.

```bash
export CodingAssistant__OwnerToken="$(openssl rand -hex 32)"
echo "$CodingAssistant__OwnerToken"
bash start.sh
```

**Your data.** The database is in the `CodingAssistant/v2` folder of your local application data: `%LOCALAPPDATA%` on Windows, usually `~/.local/share` on Linux. Set `CodingAssistant__DataDirectory` to use another private folder, and `CodingAssistant__Port` to use another port.

**Visual Studio.** Open `CodingAssistant.slnx` and start the `CodingAssistant.Host` project. Build the frontend first, as described above.

## Validate locally

```powershell
dotnet build CodingAssistant.slnx
dotnet format CodingAssistant.slnx --verify-no-changes
dotnet test --solution CodingAssistant.slnx
Push-Location src/CodingAssistant.Web
npm ci
npm run lint
npm run format:check
npm test
npm run build
Pop-Location
```

On Windows, `Test-CodingAssistant.ps1 -Full` runs all of this and the browser tests. [Local validation](docs/LOCAL_VALIDATION.md) has the details.

## Find your way around

| Folder | Contents |
|---|---|
| `src/CodingAssistant.Host` | The application you start: web server, sign-in and API |
| `src/CodingAssistant.Web` | The React frontend |
| `src/CodingAssistant.Domain`, `Application`, `Agents`, `CodeAtlas`, `Infrastructure` | Rules, use cases, agents, source analysis and storage |
| `src/CodingAssistant.NativePilot`, `Investigation` | Closed or unused work, kept apart from the application |
| `tests` | Automated tests |
| `docs` | [Current documents](docs/README.md), including the [architecture](docs/ARCHITECTURE.md), [security rules](docs/SECURITY.md) and [roadmap](docs/ROADMAP.md) |
| `archive` | [History](archive/README.md): finished scripts and plans |

No merge into `main`, hosted CI, deployment, or production execution is implied by local development work.
