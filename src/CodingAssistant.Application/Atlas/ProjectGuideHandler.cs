using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Atlas;

/// <summary>
/// Writes one guide as a durable job: one model answer per part, each checked and saved before the next is asked for.
/// A part without a usable answer is saved as such and does not stop the others. Model calls happen outside any transaction.
/// </summary>
public sealed class ProjectGuideHandler(AtlasImportService imports, IAtlasImportStore files, IProjectGuideStore guides,
    IProjectGuideWriter writer, TimeProvider clock) : IJobHandler
{
    /// <summary>Answers that are bad in themselves. Anything else, such as a missing model, stops the guide.</summary>
    private static readonly HashSet<ErrorCode> BadAnswers =
        [ErrorCode.ModelOutputRejected, ErrorCode.ModelOutputTruncated, ErrorCode.ModelOutputAborted, ErrorCode.ModelThinkingOnly];

    public string Kind => ProjectGuideService.JobKind;

    /// <summary>An interrupted guide is started again by the owner as a new one, never continued.</summary>
    public bool MayResume(JobContext job) => false;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        var (projectId, guideId) = Read(job);
        var guide = await guides.FindAsync(projectId, guideId, cancellation);
        return guide is { Status: ProjectGuideStatus.Running } && guide.SourceRevision == job.BindingSha256
            ? null : ErrorCode.InvalidState;
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var (projectId, guideId) = Read(job);
        try
        {
            var guide = await guides.FindAsync(projectId, guideId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var import = await imports.GetAsync(projectId, guide.ImportId, cancellation);
            var source = await files.FilesAsync(projectId, import.Id, cancellation);
            var facts = ProjectFactCollector.Collect(source);
            var byPath = source.ToDictionary(f => f.Path, StringComparer.Ordinal);
            foreach (var kind in Enum.GetValues<GuideSectionKind>())
            {
                var section = await WriteAsync(new GuideSectionRequest(projectId, guide.Model, guide.ModelDigest,
                    "guide:" + guideId + ":" + kind, guide.SourceRevision, kind, import.Owner + "/" + import.Repo, facts, byPath,
                    GuideExcerpts.Select(kind, source, facts)), cancellation);
                cancellation.ThrowIfCancellationRequested();
                await guides.UpdateAsync(projectId, guideId, g => g.Save(section, clock.GetUtcNow()), cancellation);
            }

            var finished = await guides.UpdateAsync(projectId, guideId, g => g.Finish(clock.GetUtcNow()), cancellation);
            return finished.Status == ProjectGuideStatus.Completed
                ? JobOutcome.Success : JobOutcome.Failure(ErrorCode.ModelOutputRejected);
        }
        catch (OperationCanceledException)
        {
            await guides.UpdateAsync(projectId, guideId, g => g.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
        catch (DomainException error)
        {
            await guides.UpdateAsync(projectId, guideId, g => g.Fail(error.Error.Code, clock.GetUtcNow()), CancellationToken.None);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await guides.UpdateAsync(projectId, guideId, g => g.Fail(ErrorCode.InternalError.Code, clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
    }

    private async Task<GuideSection> WriteAsync(GuideSectionRequest request, CancellationToken cancellation)
    {
        if (request.Excerpts.Count == 0)
        {
            return new GuideSection(request.Kind, [], 0, Answered: false);
        }

        try
        {
            return await writer.WriteAsync(request, cancellation);
        }
        catch (DomainException error) when (BadAnswers.Contains(error.Error))
        {
            return new GuideSection(request.Kind, [], 0, Answered: false);
        }
    }

    private static (ProjectId Project, string Guide) Read(JobContext job)
    {
        var payload = job.Payload<ProjectGuideJob>();
        return (ProjectId.Parse(payload.ProjectId), HexId.Require(payload.GuideId));
    }
}
