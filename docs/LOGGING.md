# Logging policy (v2)

v1 had no logging, so unexpected failures left only a generic error code. v2 logs through
`ILogger` everywhere, under these rules. They apply to every log message, exception message,
activity event payload and job record.

## Allowed
- Error codes, IDs (project, job, run), states, kinds, counts, durations
- Exception type and stack trace for unexpected failures
- Route templates (for example `/api/projects/{projectId}/activity`), never raw URLs

## Never
- Owner tokens, browser sessions, API keys or any other credential
- Prompts, model output, agent messages, specification or plan text
- Source code or file contents, diffs, build output
- Full file-system paths outside the data directory, raw request URLs or query strings
- Request or response bodies

## How it is enforced
- **Request logs:** ASP.NET Core request logging (`Microsoft.AspNetCore.Hosting.Diagnostics`) is switched off because it records raw URLs. EF Core command text is logged only at Warning and above.
- **Authentication:** the middleware never logs tokens, and tokens never appear in URLs. The SignalR hub accepts only long polling, so the token travels in the `Authorization` header.
- **Unexpected exceptions:** they are logged once, where they are turned into an error code. That happens in the endpoint filter (`INTERNAL_ERROR`, with the endpoint name) and in the job runner (job kind and ID).
- **Expected failures that replace another error:** pass the original as the `cause` of the `DomainException`. The same two places log the error code with the types of the causes (`DomainException.CauseOf`), never their messages, because those can quote an address, a path or parsed content. A `catch` that continues without failing logs or reports the types the same way. A logger that is given a whole `DomainException` prints the code, those types and the stack traces, because its `ToString` leaves the messages out.
- **Protected Observatory endpoints:** they log no cause at all, on purpose, because keys and decrypted content are involved.
- **Exception messages:** code must not put content or credentials into an exception message; use an error code instead.
- **Activity payloads:** they carry IDs, states and codes only (`ActivityEvent`, at most 4,000 characters).
- **Test:** `LoggingPolicyTests` in `CodingAssistant.Host.Tests` captures every log entry while it runs authenticated, unauthenticated and failing requests and a failing job. It asserts that no token appears.
- **Output:** logs are written only to local providers (console, debugger). There is no network sink.
