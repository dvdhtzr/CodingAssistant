# Code conventions

These conventions apply to **new and changed code**. Existing code does not
follow all of them yet; the phased code-health remediation (tracking issue
#252) brings it into line. This document changes no security boundary,
approval rule, milestone or gate.

## Tooling (reporting only for now)

| Area | Configuration | Command |
|---|---|---|
| C# layout and whitespace | `/.editorconfig` | `dotnet format <project> --verify-no-changes` |
| TypeScript / React | `src/CodingAssistant.Web/eslint.config.js` | `npm run lint` (in `src/CodingAssistant.Web`) |
| Web formatting | `src/CodingAssistant.Web/.prettierrc.json` | `npm run format:check` |
| Python tools and tests | `/ruff.toml` | `ruff check tools tests infra` |

`.\Test-CodingAssistant.ps1 -Full -Style` runs all four as **advisory** checks.
Their findings are reported as `ADVISORY` and never change the validation
outcome. They become blocking only after the Phase 1 cleanup (#245) has
brought each baseline to zero and the owner agrees.

Benchmark and browser fixtures (`benchmarks/fixtures/`,
`src/CodingAssistant.Web/tests/browser/fixtures/`) are frozen evaluation
inputs and are never reformatted.

## Formatting

- C#: Allman braces, 4-space indent, spaces around binary operators and after
  commas, **one statement per line**, lines ≤ 120 characters.
- TypeScript/CSS: Prettier settings in `.prettierrc.json` (2-space indent,
  single quotes, 100 columns).
- Formatting-only changes go in their own commits or PRs, never mixed with
  behaviour changes, so they can be reviewed with whitespace hidden.

## Data access

- **Each SQLite table has exactly one owning store.** Only the owner issues
  SQL against its tables. Other code calls the owner's methods. A change that
  spans several stores shares one connection and transaction, passed explicitly.
- Schema changes are made as versioned migrations, never by searching stored
  `CREATE TABLE` text. The migration runner arrives in #247; until then, add new
  tables next to their owning store and note them in the PR.
- Every task-scoped table must be removed when its task is deleted (directly
  or through its parent). Prefer `ON DELETE CASCADE`.

## Errors

- Error codes come from a single catalogue that also defines their HTTP status
  (#246). Until it exists, reuse an existing code where one fits, and add any
  new code to `ApiHost.Rejected()` with the correct status. Do not let it
  default to 400.
- Model output that fails validation is a provider-side failure, not a client
  error.
- Do not swallow exceptions silently. If a `catch` is intentionally empty,
  say why in one short comment. Once logging exists (#246), log it.

## Types and literals

- Roles, states and operation names are named constants or enums, not
  repeated string literals. Shared values are mirrored to TypeScript from a
  single source (#246).
- Model names are configuration, not constants in code.

## Comments

- Comments explain **why** the code is the way it is when that is not obvious.
  They do not restate what the code does.
- No history narration ("the previous transport…", "Phase 3:", "now uses…").
  History belongs in commit messages and PR descriptions.
- State each security boundary **once**, in a doc comment on the type that
  enforces it (for example the authentication middleware, the local model
  client, or the execution runner). Do not repeat policy disclaimers
  ("never grants authority…", "no cloud fallback") at every call site. The
  binding statements live in [SECURITY.md](../SECURITY.md).

## Tests

- Tests check behaviour (HTTP responses, persisted state, rendered DOM), not
  the text of source or CSS files.
- One concern per test, with a name that states the expected behaviour.
