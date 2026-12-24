using System.Collections.Concurrent;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Atlas;

/// <summary>
/// Facts about an imported commit and the owner-started guide to it. Everything is read from the saved import: no
/// network call, no build and no run. The guide itself is written by <see cref="ProjectGuideHandler"/>.
/// </summary>
public sealed class ProjectGuideService(AtlasImportService imports, IAtlasImportStore files, IProjectGuideStore guides,
    RoleModelService models, IModelCatalog catalog, IJobQueue jobs, IGuideRunResults results, TimeProvider clock)
{
    public const string JobKind = "atlas.guide";

    private const int MaxCachedImports = 8;

    private sealed record ImportFacts(ProjectFacts Facts, RunPlan Run, IReadOnlyList<string> Diagnostics);

    // An import never changes, so its facts are read once per process. Access is always checked before this is used.
    private readonly ConcurrentDictionary<string, ImportFacts> _facts = new(StringComparer.Ordinal);

    public async Task<ProjectGuidePage> ReadAsync(ProjectId projectId, string importId, CancellationToken cancellation)
    {
        var import = await imports.GetAsync(projectId, importId, cancellation);
        var known = await FactsAsync(import, cancellation);
        return new ProjectGuidePage(import, known.Facts, known.Run, known.Diagnostics,
            await guides.LatestAsync(projectId, importId, cancellation));
    }

    /// <summary>Starts a guide, or returns the one already being written for this import. The model stays fixed for the whole guide.</summary>
    public async Task<ProjectGuidePage> StartAsync(ProjectId projectId, string importId, StartProjectGuideRequest request,
        CancellationToken cancellation)
    {
        var import = await imports.GetAsync(projectId, importId, cancellation);
        if (request.SourceRevision != import.SourceRevision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (import.FileCount == 0)
        {
            throw new DomainException(ErrorCode.InvalidState); // Nothing in this commit could be read.
        }

        if (await guides.LatestAsync(projectId, importId, cancellation) is { Status: ProjectGuideStatus.Running })
        {
            return await ReadAsync(projectId, importId, cancellation);
        }

        var model = await models.InstalledAsync(projectId, AgentRole.SolutionArchitect, cancellation);
        var guide = ProjectGuide.Start(import, model, await catalog.DigestAsync(model, cancellation), clock.GetUtcNow());
        if (!await guides.TryAddAsync(guide, cancellation))
        {
            throw new DomainException(ErrorCode.Busy); // Another guide of this project is being written.
        }

        try
        {
            var job = await jobs.EnqueueAsync(JobKind, projectId, new ProjectGuideJob(projectId.Value, guide.Id),
                Sha256Hex.Parse(import.SourceRevision), cancellation);
            await guides.UpdateAsync(projectId, guide.Id, g => g.AttachJob(job), CancellationToken.None);
        }
        catch
        {
            await guides.UpdateAsync(projectId, guide.Id, g => g.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }

        return await ReadAsync(projectId, importId, cancellation);
    }

    /// <summary>Records the stop before signalling the job, so a late model reply saves nothing.</summary>
    public async Task<ProjectGuidePage> CancelAsync(ProjectId projectId, string importId, string guideId, CancellationToken cancellation)
    {
        var guide = await GetAsync(projectId, importId, guideId, cancellation);
        if (guide.Status == ProjectGuideStatus.Running)
        {
            guide = await guides.UpdateAsync(projectId, guideId, g => g.Interrupt(clock.GetUtcNow()), cancellation);
            if (guide.JobId is { } job)
            {
                await jobs.CancelAsync(job, cancellation);
            }
        }

        return await ReadAsync(projectId, importId, cancellation);
    }

    /// <summary>The finished guide as Markdown, with the newest result from the containers or marked as not built or run.</summary>
    public async Task<string> MarkdownAsync(ProjectId projectId, string importId, string guideId, CancellationToken cancellation)
    {
        var guide = await GetAsync(projectId, importId, guideId, cancellation);
        if (guide.Status == ProjectGuideStatus.Running)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var import = await imports.GetAsync(projectId, importId, cancellation);
        var known = await FactsAsync(import, cancellation);
        return GuideDocument.Markdown(import, known.Facts, known.Run, guide,
            await results.NewestAsync(projectId, importId, cancellation));
    }

    public Task<int> RecoverAsync(CancellationToken cancellation) => guides.InterruptRunningAsync(clock.GetUtcNow(), cancellation);

    private async Task<ProjectGuide> GetAsync(ProjectId projectId, string importId, string guideId, CancellationToken cancellation)
    {
        _ = await imports.GetAsync(projectId, importId, cancellation);
        var guide = await guides.FindAsync(projectId, HexId.Require(guideId), cancellation);
        return guide is not null && guide.ImportId == importId ? guide : throw new DomainException(ErrorCode.NotFound);
    }

    private async Task<ImportFacts> FactsAsync(AtlasImport import, CancellationToken cancellation)
    {
        if (_facts.TryGetValue(import.Id, out var known))
        {
            return known;
        }

        var saved = await files.FilesAsync(import.ProjectId, import.Id, cancellation);
        var read = new ImportFacts(ProjectFactCollector.Collect(saved), RunPlanner.Read(saved), Diagnostics(import.GraphJson));
        if (_facts.Count >= MaxCachedImports)
        {
            _facts.Clear();
        }

        return _facts.GetOrAdd(import.Id, read);
    }

    /// <summary>The saved reasons why files were left out. They are part of the stored graph.</summary>
    private static IReadOnlyList<string> Diagnostics(string graphJson)
    {
        try
        {
            using var graph = JsonDocument.Parse(graphJson);
            return graph.RootElement.TryGetProperty("Diagnostics", out var saved) && saved.ValueKind == JsonValueKind.Array
                ? [.. saved.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.String).Select(d => d.GetString()!)]
                : throw new DomainException(ErrorCode.AtlasSnapshotCorrupt);
        }
        catch (JsonException exception)
        {
            throw new DomainException(ErrorCode.AtlasSnapshotCorrupt, exception);
        }
    }
}
