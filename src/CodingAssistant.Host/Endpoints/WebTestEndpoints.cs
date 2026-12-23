using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// Tests of a simple web project in Docker: the proposed list, the owner's approval, one approved run and its saved result.
/// The host decides which versions may run. No request can change that, and a result never marks a project as verified.
/// </summary>
public static class WebTestEndpoints
{
    public sealed record V9WebTestStep(string Action, string? Target, string? Value);

    public sealed record V9WebTest(string Id, string Title, string SourceKind, string Requirement, IReadOnlyList<V9WebTestStep> Steps);

    public sealed record V9WebTestList(string Id, string Status, string? ErrorCode, string? TestsSha256, bool ChangedByOwner, string Model,
        string CreatedUtc, IReadOnlyList<V9WebTest> Tests);

    public sealed record V9WebTestResult(string Id, string Title, bool Passed, int? Step, V9WebTestStep? FailedStep, string? Reason, string Seen);

    public sealed record V9WebTestProblem(string Code, string File, string Reference);

    public sealed record V9WebTestRun(string Id, string ListId, string SourceSha256, string State, string? Stage, string? Status, string? Reason,
        string? ContainerId, bool ContainerRemoved, string StartedUtc, string? FinishedUtc, IReadOnlyList<V9WebTestProblem> Problems,
        IReadOnlyList<V9WebTestResult> Results);

    public sealed record V9WebTestVersion(string RunId, string SourceSha256, string ReviewBindingSha256, int Files, bool Allowed);

    /// <summary><c>Version</c> is null when the latest code is not a finished simple web project.</summary>
    public sealed record V9WebTestPage(V9WebTestVersion? Version, bool DockerReady, string? DockerReason, string? DockerCheckedUtc,
        V9WebTestList? List, IReadOnlyList<V9WebTestRun> Runs);

    public static RouteGroupBuilder MapWebTestEndpoints(this RouteGroupBuilder api)
    {
        const string tests = "/projects/{projectId}/web-tests";

        api.MapGet(tests, async (string projectId, WebTestService service, CancellationToken cancellation) =>
            Results.Ok(View(await service.ReadAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9WebTests").Produces<V9WebTestPage>();

        api.MapPost(tests + "/lists", async (string projectId, ProposeWebTestsRequest request, WebTestService service, CancellationToken cancellation) =>
            Results.Ok(View(await service.ProposeAsync(ProjectId.Parse(projectId), request, cancellation))))
            .WithName("V9ProposeWebTests").Produces<V9WebTestPage>();

        api.MapPost(tests + "/lists/{listId}/approve", async (string projectId, string listId, ApproveWebTestsRequest request,
            WebTestService service, CancellationToken cancellation) =>
            Results.Ok(View(await service.ApproveAsync(ProjectId.Parse(projectId), listId, request, cancellation))))
            .WithName("V9ApproveWebTests").Produces<V9WebTestPage>();

        api.MapPost(tests + "/runs", async (string projectId, StartWebTestRunRequest request, WebTestService service, CancellationToken cancellation) =>
            Results.Ok(View(await service.StartAsync(ProjectId.Parse(projectId), request, cancellation))))
            .WithName("V9StartWebTestRun").Produces<V9WebTestPage>();

        api.MapPost(tests + "/{id}/cancel", async (string projectId, string id, WebTestService service, CancellationToken cancellation) =>
            Results.Ok(View(await service.CancelAsync(ProjectId.Parse(projectId), id, cancellation))))
            .WithName("V9CancelWebTests").Produces<V9WebTestPage>();

        return api;
    }

    private static V9WebTestPage View(WebTestPage page) => new(
        page.Scope is { } s ? new V9WebTestVersion(s.RunId, s.SourceSha256, s.ReviewBindingSha256, s.SourceFiles, page.Permission is not null) : null,
        page.Readiness.Ready, page.Readiness.Reason, page.Readiness.CheckedUtc?.UtcDateTime.ToString("O"),
        page.List is { } list ? View(list) : null, [.. page.Runs.Select(View)]);

    private static V9WebTestList View(WebTestList list) => new(list.Id, list.Status.ToString(), list.ErrorCode, list.TestsSha256,
        list.TestsSha256 != list.ProposedSha256, list.Model, list.CreatedUtc.UtcDateTime.ToString("O"),
        [.. list.Tests.Select(t => new V9WebTest(t.Id, t.Title, t.Source.Kind, t.Source.Reference, [.. t.Steps.Select(View)]))]);

    private static V9WebTestStep View(WebTestStep step) => new(step.Action, step.Target, step.Value);

    private static V9WebTestRun View(WebTestRun run)
    {
        var report = run.Report;
        return new(run.Id, run.ListId, run.SourceSha256, run.State.ToString(), run.Stage, run.Status, report?.Reason, report?.ContainerId,
            run.ContainerRemoved, run.StartedUtc.UtcDateTime.ToString("O"), run.FinishedUtc?.UtcDateTime.ToString("O"),
            [.. (report?.Problems ?? []).Select(p => new V9WebTestProblem(p.Code, p.File, p.Reference))],
            [.. (report?.Results ?? []).Select(r => new V9WebTestResult(r.Id, r.Title ?? r.Id, r.Passed, r.Step,
                r.FailedStep is { } step ? View(step) : null, r.Reason, r.Seen))]);
    }
}
