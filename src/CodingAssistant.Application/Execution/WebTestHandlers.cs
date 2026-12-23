using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Execution;

/// <summary>Lets QA write one proposal from the approved requirements. A stopped job is never continued.</summary>
public sealed class WebTestListHandler(IWebTestStore store, IEngineeringVerificationReader sources, ISourceSmokeScopeInspector scopes,
    Projects.IProjectStore projects, IWebTestListWriter writer, TimeProvider clock) : IJobHandler
{
    public string Kind => WebTestService.ListJobKind;

    public bool MayResume(JobContext job) => false;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var payload = job.Payload<WebTestListJob>();
        var project = ProjectId.Parse(payload.ProjectId);
        try
        {
            var list = await store.FindListAsync(project, payload.ListId, cancellation);
            if (list is not { Status: WebTestListStatus.Writing, RunId: { } runId })
            {
                return JobOutcome.Failure(ErrorCode.InvalidState);
            }

            var source = await sources.ReadAsync(project, runId, cancellation);
            if (scopes.Inspect(source)?.SourceSha256 != job.BindingSha256)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            var objective = (await projects.FindAsync(project, cancellation) ?? throw new DomainException(ErrorCode.NotFound)).Objective;
            var tests = await writer.WriteAsync(new WebTestListRequest(project, list.Model, list.ModelDigest, "web-tests:" + list.Id,
                job.BindingSha256!, objective, source.State.Planning.Specification!.Content,
                QaReviewContract.Criteria(source.State.Planning.LatestPlan!), WebPageNames.Of(source.State.Sources)), cancellation);
            cancellation.ThrowIfCancellationRequested();
            await store.UpdateListAsync(project, list.Id, l => l.Propose(tests, clock.GetUtcNow()), cancellation);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await store.UpdateListAsync(project, payload.ListId, l => l.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
        catch (DomainException error)
        {
            await store.UpdateListAsync(project, payload.ListId, l => l.Fail(error.Error.Code, clock.GetUtcNow()), CancellationToken.None);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await store.UpdateListAsync(project, payload.ListId, l => l.Fail(ErrorCode.InternalError.Code, clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
    }
}

/// <summary>Carries out one approved run and saves its result. A run that was cut off is never repeated by itself.</summary>
public sealed class WebTestRunHandler(IWebTestStore store, IEngineeringVerificationReader sources, ISourceSmokeScopeInspector scopes,
    IWebTestRunner runner, IActivityNotifier notifier, TimeProvider clock) : IJobHandler
{
    public string Kind => WebTestService.RunJobKind;

    public bool MayResume(JobContext job) => false;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var payload = job.Payload<WebTestRunJob>();
        var project = ProjectId.Parse(payload.ProjectId);
        var run = await store.FindRunAsync(project, payload.RunId, cancellation);
        if (run is not { State: WebTestRunState.Running })
        {
            return JobOutcome.Failure(ErrorCode.InvalidState);
        }

        try
        {
            var list = await store.FindListAsync(project, run.ListId, cancellation);
            var source = await sources.ReadAsync(project, run.RunId, cancellation);
            var scope = scopes.Inspect(source);
            if (scope is null || scope.ReviewBindingSha256 != job.BindingSha256 || scope.ReviewBindingSha256 != run.ReviewBindingSha256 ||
                scope.SourceSha256 != run.SourceSha256 || list is not { Status: WebTestListStatus.Approved } || list.TestsSha256 != run.ListSha256)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            var report = await runner.RunAsync(new WebTestRunRequest(run.Id, "engineering-run:" + run.RunId, run.SourceSha256,
                source.State.Sources, list.TestsJson!, run.Pins), async stage =>
                {
                    await store.UpdateRunAsync(project, run.Id, r => r.Reach(stage), CancellationToken.None);
                    await notifier.NotifyAsync(project, CancellationToken.None);
                }, cancellation);
            var tests = list.Tests;
            await store.UpdateRunAsync(project, run.Id, r => r.Record(report, tests, clock.GetUtcNow()), CancellationToken.None);
            cancellation.ThrowIfCancellationRequested();
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await EndAsync(project, run.Id);
            throw;
        }
        catch (DomainException error)
        {
            await EndAsync(project, run.Id, error.Error.Code);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await EndAsync(project, run.Id, ErrorCode.InternalError.Code);
            throw;
        }
    }

    private Task EndAsync(ProjectId project, string id, string? reason = null) =>
        store.UpdateRunAsync(project, id, run =>
        {
            if (reason is null)
            {
                run.Interrupt(clock.GetUtcNow());
            }
            else
            {
                run.Record(new WebTestReport("VERIFICATION_BLOCKED", [], [], null, false, false, reason), [], clock.GetUtcNow());
            }
        }, CancellationToken.None);
}
