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
    public static RouteGroupBuilder MapAtlasImportEndpoints(this RouteGroupBuilder api)
    {
        const string imports = "/projects/{projectId}/atlas-imports";

        api.MapGet(imports, async (string projectId, AtlasImportService atlas, CancellationToken cancellation) =>
            Results.Ok((await atlas.ListAsync(ProjectId.Parse(projectId), cancellation)).Select(View)));

        api.MapPost(imports, async (string projectId, AtlasImportRequest request, AtlasImportService atlas,
            CancellationToken cancellation) =>
            Results.Ok(View(await atlas.ImportAsync(ProjectId.Parse(projectId), request, cancellation))));

        api.MapGet(imports + "/drift", async (string projectId, string from, string to, AtlasImportService atlas,
            CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            return Results.Ok(CodeAtlasImportedCommitDrift.Compare(
                WithGraph(await atlas.GetAsync(id, from, cancellation)), WithGraph(await atlas.GetAsync(id, to, cancellation))));
        });

        api.MapGet(imports + "/{importId}", async (string projectId, string importId, AtlasImportService atlas,
            CancellationToken cancellation) =>
            Results.Ok(WithGraph(await atlas.GetAsync(ProjectId.Parse(projectId), importId, cancellation))));

        api.MapGet(imports + "/{importId}/file", async (string projectId, string importId, string? path, AtlasImportService atlas,
            CancellationToken cancellation) =>
        {
            var file = await atlas.FileAsync(ProjectId.Parse(projectId), importId, path, cancellation);
            return Results.Ok(new { file.Path, file.Sha256, file.Content });
        });

        api.MapGet(imports + "/{importId}/path", async (string projectId, string importId, string from, string to, int? maxHops,
            AtlasImportService atlas, CancellationToken cancellation) =>
            Results.Ok(CodeAtlasPathFinder.Trace(
                WithGraph(await atlas.GetAsync(ProjectId.Parse(projectId), importId, cancellation)).Graph, from, to, maxHops ?? 6)));

        return api;
    }

    private static AtlasImportedRepository View(AtlasImport i) =>
        new(i.Id, i.ProjectId.Value, i.RepositoryUrl, i.CommitSha, i.SourceRevision, i.Coverage, i.FileCount, i.ExcludedFiles,
            i.CreatedUtc.UtcDateTime.ToString("O"));

    /// <summary>The stored graph, checked against its import and revision (v1 <c>Get</c>).</summary>
    private static AtlasImportedRepositoryGraph WithGraph(AtlasImport import)
    {
        AtlasSnapshot? graph;
        try
        {
            graph = JsonSerializer.Deserialize<AtlasSnapshot>(import.GraphJson);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.AtlasSnapshotCorrupt);
        }

        return graph is not null && graph.RunId == import.Id && graph.SourceRevision == import.SourceRevision
            ? new AtlasImportedRepositoryGraph(View(import), graph)
            : throw new DomainException(ErrorCode.AtlasSnapshotCorrupt);
    }
}
