using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// Building and testing a project from GitHub in Docker: what would be done, the owner's approval of one run, and its result.
/// The host decides which versions may run. No request can change that, and a result never marks a project as verified.
/// </summary>
public static class RepositoryRunEndpoints
{
    public sealed record V9RepositoryPart(string Name, bool Build, bool Test);

    public sealed record V9RepositoryStep(string Kind, string Part, string Status, int Seconds, string Output, int? Passed, int? Failed,
        int? Skipped, IReadOnlyList<string> FailedTests);

    public sealed record V9RepositoryRun(string Id, string SourceSha256, string State, string? Step, string? StepPart, string? Outcome,
        string? Reason, bool ContainersRemoved, string StartedUtc, string? FinishedUtc, IReadOnlyList<V9RepositoryStep> Steps);

    /// <summary><c>SourceSha256</c> is null while this version may not run.</summary>
    public sealed record V9RepositoryRunPage(string ImportId, string SourceRevision, string? SourceSha256, bool DockerReady,
        IReadOnlyList<V9RepositoryPart> Parts, IReadOnlyList<V9RepositoryRun> Runs);

    public static RouteGroupBuilder MapRepositoryRunEndpoints(this RouteGroupBuilder api)
    {
        const string runs = "/projects/{projectId}/atlas-imports/{importId}/runs";

        api.MapGet(runs, async (string projectId, string importId, RepositoryRunService service, CancellationToken cancellation) =>
            Results.Ok(View(await service.ReadAsync(ProjectId.Parse(projectId), importId, cancellation))))
            .WithName("V9RepositoryRuns").Produces<V9RepositoryRunPage>();

        api.MapPost(runs, async (string projectId, string importId, StartRepositoryRunRequest request, RepositoryRunService service,
            CancellationToken cancellation) =>
            Results.Ok(View(await service.StartAsync(ProjectId.Parse(projectId), importId, request, cancellation))))
            .WithName("V9StartRepositoryRun").Produces<V9RepositoryRunPage>();

        api.MapPost(runs + "/{runId}/cancel", async (string projectId, string importId, string runId, RepositoryRunService service,
            CancellationToken cancellation) =>
            Results.Ok(View(await service.CancelAsync(ProjectId.Parse(projectId), importId, runId, cancellation))))
            .WithName("V9CancelRepositoryRun").Produces<V9RepositoryRunPage>();

        return api;
    }

    private static V9RepositoryRunPage View(RepositoryRunPage page) => new(page.Import.Id, page.Import.SourceRevision,
        page.Allowed?.SourceSha256, page.NotReady is null, [.. page.Targets.Select(t => new V9RepositoryPart(t.Name, t.Build, t.Test))],
        [.. page.Runs.Select(View)]);

    private static V9RepositoryRun View(RepositoryRun run)
    {
        var report = run.Report;
        return new(run.Id, run.SourceSha256, run.State.ToString(), run.Step?.ToString(), run.StepPart, run.Outcome?.ToString(), report?.Reason,
            run.ContainersRemoved, run.StartedUtc.UtcDateTime.ToString("O"), run.FinishedUtc?.UtcDateTime.ToString("O"),
            [.. (report?.Steps ?? []).Select(s => new V9RepositoryStep(s.Kind.ToString(), s.Part, s.Status.ToString(), s.Seconds, s.Output,
                s.Tests?.Passed, s.Tests?.Failed, s.Tests?.Skipped, s.FailedTests))]);
    }
}
