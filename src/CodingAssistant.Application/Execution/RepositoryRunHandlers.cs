using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>Carries out one approved run and saves its result. A run that was cut off is never repeated by itself.</summary>
public sealed class RepositoryRunHandler(IRepositoryRunStore store, AtlasImportService imports, IGitHubArchiveDownloader downloader,
    IRepositoryArchiveReader reader, IRepositoryRunner runner, RepositoryCleanUp cleanUp, TimeProvider clock) : IJobHandler
{
    public string Kind => RepositoryRunService.RunJobKind;

    public bool MayResume(JobContext job) => false;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var payload = job.Payload<RepositoryRunJob>();
        var project = ProjectId.Parse(payload.ProjectId);
        var run = await store.FindAsync(project, payload.RunId, cancellation);
        if (run is not { State: RepositoryRunState.Running })
        {
            return JobOutcome.Failure(ErrorCode.InvalidState);
        }

        try
        {
            var import = await imports.GetAsync(project, run.ImportId, cancellation);
            if (run.SourceSha256 != job.BindingSha256 ||
                runner.Allowed(import.Owner, import.Repo, import.CommitSha)?.SourceSha256 != run.SourceSha256)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            // Only text files were saved for reading. A build needs all files of the same commit.
            var archive = await downloader.DownloadAsync(GitHubCommit.Parse(import.RepositoryUrl, import.CommitSha), cancellation);
            if (reader.Fingerprint(archive) != run.SourceSha256)
            {
                throw new DomainException(ErrorCode.SourceScopeChanged);
            }

            if (!await cleanUp.AllAsync(cancellation))
            {
                throw new DomainException(ErrorCode.DockerCheckRequired);
            }

            await store.UpdateAsync(project, run.Id, r => r.EnterDocker(), cancellation);
            var report = await runner.RunAsync(new RepositoryRunRequest(run.Id, run.SourceSha256, archive, run.Targets),
                (step, part) => store.UpdateAsync(project, run.Id, r => r.Reach(step, part), CancellationToken.None), cancellation);
            await store.UpdateAsync(project, run.Id, r => r.Record(report, clock.GetUtcNow()), CancellationToken.None);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await EndAsync(project, run.Id, r => r.Interrupt(clock.GetUtcNow()));
            throw;
        }
        catch (DomainException error)
        {
            await EndAsync(project, run.Id, r => r.Record(new RepositoryRunReport([], false, error.Error.Code), clock.GetUtcNow()));
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await EndAsync(project, run.Id, r => r.Record(new RepositoryRunReport([], false, ErrorCode.InternalError.Code), clock.GetUtcNow()));
            throw;
        }
    }

    /// <summary>Asks Docker first whether everything is gone, because the run ended without saying so.</summary>
    private async Task EndAsync(ProjectId project, string id, Action<RepositoryRun> end)
    {
        var clean = await store.FindAsync(project, id, CancellationToken.None) is { ContainersRemoved: true } ||
            await runner.CleanUpAsync(id, CancellationToken.None);
        await store.UpdateAsync(project, id, run =>
        {
            end(run);
            if (clean)
            {
                run.ConfirmRemoved();
            }
        }, CancellationToken.None);
    }
}

/// <summary>Removes what ended runs left in Docker, each by its own label, so another copy of the app is never touched.</summary>
public sealed class RepositoryCleanUp(IRepositoryRunStore store, IRepositoryRunner runner)
{
    /// <summary>False when something may still be there.</summary>
    public async Task<bool> AllAsync(CancellationToken cancellation)
    {
        var clean = true;
        foreach (var run in await store.LeftBehindAsync(cancellation))
        {
            if (await runner.CleanUpAsync(run.Id, cancellation))
            {
                await store.UpdateAsync(run.ProjectId, run.Id, r => r.ConfirmRemoved(), cancellation);
            }
            else
            {
                clean = false;
            }
        }

        return clean;
    }
}

/// <summary>Runs once after a start of the app that found an interrupted run. A failure is tried again before the next run.</summary>
public sealed class RepositoryCleanUpHandler(RepositoryCleanUp cleanUp) : IJobHandler
{
    public string Kind => RepositoryRunService.CleanUpJobKind;

    public bool MayResume(JobContext job) => false;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation) =>
        await cleanUp.AllAsync(cancellation) ? JobOutcome.Success : JobOutcome.Failure(ErrorCode.DockerCheckRequired);
}
