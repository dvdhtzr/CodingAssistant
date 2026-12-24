using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Changes;

/// <summary>Asks the model which files it needs and then for the edits. Model calls happen outside any transaction.</summary>
public sealed class ProjectChangeHandler(AtlasImportService imports, IAtlasImportStore files, IProjectChangeStore changes,
    IProjectChangeWriter writer, TimeProvider clock) : IJobHandler
{
    public string Kind => ProjectChangeService.JobKind;

    /// <summary>The owner asks again instead, so one request never costs a second answer unseen.</summary>
    public bool MayResume(JobContext job) => false;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        var (projectId, changeId) = Read(job);
        var change = await changes.FindAsync(projectId, changeId, cancellation);
        return change is { Status: ProjectChangeStatus.Running } && change.SourceRevision == job.BindingSha256 ? null : ErrorCode.InvalidState;
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var (projectId, changeId) = Read(job);
        try
        {
            var change = await changes.FindAsync(projectId, changeId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var import = await imports.GetAsync(projectId, change.ImportId, cancellation);
            var source = await files.FilesAsync(projectId, import.Id, cancellation);
            var byPath = source.ToDictionary(f => f.Path, StringComparer.Ordinal);
            var call = new ProjectChangeCall(projectId, change.Model, change.ModelDigest, "change:" + changeId, change.SourceRevision, change.Request, byPath);
            var chosen = await writer.ChooseAsync(call, ChangeExcerpts.Candidates(change.Request, source), cancellation);
            var proposed = await writer.ProposeAsync(call, ChangeExcerpts.Of(change.Request, chosen), cancellation);
            cancellation.ThrowIfCancellationRequested();
            await changes.UpdateAsync(projectId, changeId, c => c.Propose(proposed.Summary, proposed.Edits, byPath, clock.GetUtcNow()), cancellation);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await changes.UpdateAsync(projectId, changeId, c => c.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
        catch (DomainException error)
        {
            await changes.UpdateAsync(projectId, changeId, c => c.Fail(error.Error.Code, clock.GetUtcNow()), CancellationToken.None);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await changes.UpdateAsync(projectId, changeId, c => c.Fail(ErrorCode.InternalError.Code, clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
    }

    private static (ProjectId Project, string Change) Read(JobContext job)
    {
        var payload = job.Payload<ProjectChangeJob>();
        return (ProjectId.Parse(payload.ProjectId), HexId.Require(payload.ChangeId));
    }
}
