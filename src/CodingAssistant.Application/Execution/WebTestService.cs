using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>
/// Tests of a simple web project in Docker: QA proposes a list, the owner approves it, and the owner starts each run of
/// one exact version. <see cref="IWebTestRunner"/> decides whether that version may run at all.
/// </summary>
public sealed class WebTestService(IWebTestStore store, EngineeringService engineering, IEngineeringVerificationReader sources,
    ISourceSmokeScopeInspector scopes, IWebTestRunner runner, RoleModelService models, IModelCatalog catalog, IJobQueue jobs,
    TimeProvider clock)
{
    public const string ListJobKind = "web-tests.propose";
    public const string RunJobKind = "web-tests.run";

    private const int ShownRuns = 10;

    public async Task<WebTestPage> ReadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        var scope = await LatestScopeAsync(projectId, cancellation);
        return new WebTestPage(scope, runner.Readiness(), scope is null ? null : runner.PermissionFor(scope.SourceSha256),
            scope is null ? null : await store.LatestListAsync(projectId, scope.PlanSha256, cancellation),
            await store.RunsAsync(projectId, ShownRuns, cancellation));
    }

    /// <summary>Asks QA for a list. Nothing runs, and the list counts only after the owner approved it.</summary>
    public async Task<WebTestPage> ProposeAsync(ProjectId projectId, ProposeWebTestsRequest request, CancellationToken cancellation)
    {
        var (scope, source) = await RequireScopeAsync(projectId, request.RunId, request.SourceSha256, cancellation);
        var model = await models.InstalledAsync(projectId, AgentRole.QaEngineer, cancellation);
        var list = WebTestList.Start(projectId, scope.RunId, scope.PlanSha256, source.State.Run.SpecificationSha256, model,
            await catalog.DigestAsync(model, cancellation), clock.GetUtcNow());
        if (!await store.TryAddAsync(list, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        try
        {
            var job = await jobs.EnqueueAsync(ListJobKind, projectId, new WebTestListJob(projectId.Value, list.Id),
                Sha256Hex.Parse(scope.SourceSha256), cancellation);
            await store.UpdateListAsync(projectId, list.Id, l => l.AttachJob(job), CancellationToken.None);
        }
        catch
        {
            await store.UpdateListAsync(projectId, list.Id, l => l.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }

        return await ReadAsync(projectId, cancellation);
    }

    public async Task<WebTestPage> ApproveAsync(ProjectId projectId, string listId, ApproveWebTestsRequest request, CancellationToken cancellation)
    {
        var scope = await LatestScopeAsync(projectId, cancellation);
        var list = await store.FindListAsync(projectId, HexId.Require(listId), cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (scope is null || scope.PlanSha256 != list.PlanSha256)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        await store.UpdateListAsync(projectId, list.Id, l => l.Approve(request.TestsSha256, request.Tests, clock.GetUtcNow()), cancellation);
        return await ReadAsync(projectId, cancellation);
    }

    /// <summary>Starts one approved run. The version, the list and the permission are all checked again when the job begins.</summary>
    public async Task<WebTestPage> StartAsync(ProjectId projectId, StartWebTestRunRequest request, CancellationToken cancellation)
    {
        if (!request.AcceptContainerRun)
        {
            throw new DomainException(ErrorCode.SmokeIsolationAckRequired);
        }

        var (scope, _) = await RequireScopeAsync(projectId, request.RunId, request.SourceSha256, cancellation);
        var list = await store.FindListAsync(projectId, HexId.Require(request.ListId), cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (scope.ReviewBindingSha256 != request.ReviewBindingSha256 || list.TestsSha256 != request.TestsSha256)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        var permission = runner.PermissionFor(scope.SourceSha256) ?? throw new DomainException(ErrorCode.ExecutionUnavailable);
        if (runner.Readiness() is not { Ready: true, Pins: { } pins })
        {
            throw new DomainException(ErrorCode.DockerCheckRequired);
        }

        var run = WebTestRun.Start(scope, list, permission, pins, clock.GetUtcNow());
        if (!await store.TryAddAsync(run, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        try
        {
            var job = await jobs.EnqueueAsync(RunJobKind, projectId, new WebTestRunJob(projectId.Value, run.Id),
                Sha256Hex.Parse(run.ReviewBindingSha256), cancellation);
            await store.UpdateRunAsync(projectId, run.Id, r => r.AttachJob(job), CancellationToken.None);
        }
        catch
        {
            await store.UpdateRunAsync(projectId, run.Id, r => r.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }

        return await ReadAsync(projectId, cancellation);
    }

    /// <summary>Stops the writing of a list or a run. A run stays "running" until its container is gone.</summary>
    public async Task<WebTestPage> CancelAsync(ProjectId projectId, string id, CancellationToken cancellation)
    {
        _ = HexId.Require(id);
        if (await store.FindRunAsync(projectId, id, cancellation) is { } run)
        {
            if (run is { State: WebTestRunState.Running, JobId: { } job })
            {
                await jobs.CancelAsync(job, cancellation);
                await EndQueuedAsync(projectId, run, job, cancellation);
            }
        }
        else
        {
            var list = await store.FindListAsync(projectId, id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            if (list.Status == WebTestListStatus.Writing)
            {
                await store.UpdateListAsync(projectId, id, l => l.Interrupt(clock.GetUtcNow()), cancellation);
                if (list.JobId is { } writing)
                {
                    await jobs.CancelAsync(writing, cancellation);
                }
            }
        }

        return await ReadAsync(projectId, cancellation);
    }

    public Task RecoverAsync(CancellationToken cancellation) => store.RecoverAsync(clock.GetUtcNow(), cancellation);

    // A run that was still waiting for its turn has no container and no handler that would end it.
    private async Task EndQueuedAsync(ProjectId projectId, WebTestRun run, JobId job, CancellationToken cancellation)
    {
        if (await jobs.WaitAsync(job, cancellation) is { IsTerminal: true })
        {
            await store.UpdateRunAsync(projectId, run.Id, r => r.Interrupt(clock.GetUtcNow()), CancellationToken.None);
        }
    }

    private async Task<SourceSmokeScopeBinding?> LatestScopeAsync(ProjectId projectId, CancellationToken cancellation) =>
        await engineering.LatestAsync(projectId, cancellation) is { Run.Status: EngineeringRunStatus.Generated } latest
            ? scopes.InspectForWebTests(await sources.ReadAsync(projectId, latest.Run.Id, cancellation))
            : null;

    private async Task<(SourceSmokeScopeBinding Scope, VerificationSource Source)> RequireScopeAsync(ProjectId projectId, string runId,
        string sourceSha256, CancellationToken cancellation)
    {
        var source = await sources.ReadAsync(projectId, HexId.Require(runId), cancellation);
        var scope = scopes.InspectForWebTests(source);
        return scope is not null && scope.SourceSha256 == sourceSha256 ? (scope, source) : throw new DomainException(ErrorCode.SourceScopeChanged);
    }
}
