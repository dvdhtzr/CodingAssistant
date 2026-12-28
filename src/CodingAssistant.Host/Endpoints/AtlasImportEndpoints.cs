using System.Text.Json;
using CodingAssistant.Application.Atlas;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// Code Atlas imports of exact public GitHub commits (v1 <c>atlas-imports</c> endpoints). Read-only: imported
/// source is indexed and shown, never built, run or trusted as instructions.
/// </summary>
public static class AtlasImportEndpoints
{
    public sealed record V9ImportedFile(string Path, string Sha256, string Content);
    public static RouteGroupBuilder MapAtlasImportEndpoints(this RouteGroupBuilder api)
    {
        const string imports = "/projects/{projectId}/atlas-imports";

        api.MapGet(imports, async (string projectId, AtlasImportService atlas, CancellationToken cancellation) =>
            Results.Ok((await atlas.ListAsync(ProjectId.Parse(projectId), cancellation)).Select(View)))
            .WithName("V9AtlasImports").Produces<IEnumerable<AtlasImportedRepository>>();

        api.MapPost(imports, async (string projectId, AtlasImportRequest request, AtlasImportService atlas,
            CancellationToken cancellation) =>
            Results.Ok(View(await atlas.ImportAsync(ProjectId.Parse(projectId), request, cancellation))))
            .WithName("V9ImportAtlas").Produces<AtlasImportedRepository>();

        api.MapGet(imports + "/drift", async (string projectId, string from, string to, AtlasImportService atlas,
            CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            return Results.Ok(CodeAtlasImportedCommitDrift.Compare(
                WithGraph(await atlas.GetAsync(id, from, cancellation)), WithGraph(await atlas.GetAsync(id, to, cancellation))));
        })
            .WithName("V9ImportedAtlasDrift").Produces<AtlasImportedCommitDriftReport>();

        api.MapGet(imports + "/{importId}", async (string projectId, string importId, AtlasImportService atlas,
            CancellationToken cancellation) =>
            Results.Ok(WithGraph(await atlas.GetAsync(ProjectId.Parse(projectId), importId, cancellation))))
            .WithName("V9AtlasImport").Produces<AtlasImportedRepositoryGraph>();

        api.MapGet(imports + "/{importId}/file", async (string projectId, string importId, string? path, AtlasImportService atlas,
            CancellationToken cancellation) =>
        {
            var file = await atlas.FileAsync(ProjectId.Parse(projectId), importId, path, cancellation);
            return Results.Ok(new V9ImportedFile(file.Path, file.Sha256, file.Content));
        })
            .WithName("V9AtlasImportFile").Produces<V9ImportedFile>();

        api.MapGet(imports + "/{importId}/unity-static-profile", async (string projectId, string importId,
            AtlasImportService atlas, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var import = await atlas.GetAsync(id, importId, cancellation);
            var files = await atlas.FilesAsync(id, importId, cancellation);
            return Results.Ok(UnityProjectStaticProfile.Inspect(files, import.SourceRevision));
        })
            .WithName("V9UnityStaticProfile").Produces<UnityProjectStaticReport>();

        api.MapGet(imports + "/{importId}/path", async (string projectId, string importId, string from, string to, int? maxHops,
            AtlasImportService atlas, CancellationToken cancellation) =>
            Results.Ok(CodeAtlasPathFinder.Trace(
                WithGraph(await atlas.GetAsync(ProjectId.Parse(projectId), importId, cancellation)).Graph, from, to, maxHops ?? 6)))
            .WithName("V9AtlasImportPath").Produces<AtlasPathResult>();

        return api;
    }

    /// <summary>
    /// A repository import, as this endpoint group reports one. A pinned local artifact is not a
    /// repository and is refused here rather than described as one with an empty address; the service
    /// keeps it out of these listings, and this is the second stop if it ever reaches them.
    /// </summary>
    internal static AtlasImportedRepository View(AtlasImport i) =>
        i.RepositoryUrl is { } repository
            ? new(i.Id, i.ProjectId.Value, repository, i.CommitSha, i.SourceRevision, i.Coverage, i.FileCount,
                i.ExcludedFiles, i.CreatedUtc.UtcDateTime.ToString("O"))
            : throw new DomainException(ErrorCode.NotFound);

    /// <summary>The stored graph, checked against its import and revision (v1 <c>Get</c>).</summary>
    private static AtlasImportedRepositoryGraph WithGraph(AtlasImport import)
    {
        AtlasSnapshot? graph;
        try
        {
            graph = JsonSerializer.Deserialize<AtlasSnapshot>(import.GraphJson);
        }
        catch (JsonException exception)
        {
            throw new DomainException(ErrorCode.AtlasSnapshotCorrupt, exception);
        }

        return graph is not null && graph.RunId == import.Id && graph.SourceRevision == import.SourceRevision
            ? new AtlasImportedRepositoryGraph(View(import), graph)
            : throw new DomainException(ErrorCode.AtlasSnapshotCorrupt);
    }
}
