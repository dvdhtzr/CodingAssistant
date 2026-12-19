using System.IO.Compression;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Project drafts and static HTML previews (v1 <c>draft-build</c> and <c>/html</c>). Source text only.</summary>
public static class DraftEndpoints
{
    public sealed record DraftInfo(string Id, string ProjectId, int SpecificationVersion, string SpecificationSha256, string Model,
        string State, string Phase, string? ErrorCode, string? ArchitectureSha256, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);

    public sealed record DraftView(DraftInfo Job, IReadOnlyList<object> Events, IReadOnlyList<object> Files)
    {
        public static DraftView From(ProjectDraftState s) => new(
            new DraftInfo(s.Draft.Id, s.Draft.ProjectId.Value, s.Draft.SpecificationVersion, s.Draft.SpecificationSha256,
                s.Draft.Model, s.Draft.Status.ToString(), s.Draft.Phase, s.Draft.ErrorCode, s.Draft.ArchitectureSha256,
                s.Draft.CreatedUtc, s.Draft.UpdatedUtc),
            [.. s.Events.Select(e => (object)new { e.Sequence, e.Kind, e.Detail, e.CreatedUtc })],
            [.. s.Files.Select(f => (object)new { f.Path, f.Purpose, f.Content, f.Sha256, f.CreatedUtc })]);
    }

    public static RouteGroupBuilder MapDraftEndpoints(this RouteGroupBuilder api)
    {
        const string drafts = "/projects/{projectId}/draft-build";

        api.MapGet(drafts, async (string projectId, DraftService service, CancellationToken cancellation) =>
        {
            var latest = await service.LatestAsync(ProjectId.Parse(projectId), cancellation);
            return Results.Ok(new { available = latest is not null, snapshot = latest is null ? null : DraftView.From(latest) });
        });

        api.MapPost(drafts, async (string projectId, StartDraftRequest request, DraftService service, CancellationToken cancellation) =>
        {
            var state = await service.StartAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Accepted($"/api/projects/{projectId}/draft-build", DraftView.From(state));
        });

        api.MapPost(drafts + "/{draftId}/cancel", async (string projectId, string draftId, DraftService service,
            CancellationToken cancellation) =>
            Results.Ok(DraftView.From(await service.CancelAsync(ProjectId.Parse(projectId), draftId, cancellation))));

        api.MapGet(drafts + "/{draftId}/zip", async (string projectId, string draftId, DraftService service,
            CancellationToken cancellation) =>
        {
            var state = await service.GetAsync(ProjectId.Parse(projectId), draftId, cancellation);
            return Results.File(Zip(state.DownloadableFiles()), "application/zip", "codingassistant-project-draft.zip");
        });

        api.MapGet("/projects/{projectId}/html", async (string projectId, HtmlPreviewService previews, CancellationToken cancellation) =>
        {
            var artifact = await previews.LatestAsync(ProjectId.Parse(projectId), cancellation);
            return Results.Ok(new { available = artifact is not null, artifact = artifact is null ? null : View(artifact) });
        });

        api.MapPost("/projects/{projectId}/html", async (string projectId, CreateHtmlPreviewRequest request, HtmlPreviewService previews,
            CancellationToken cancellation) =>
            Results.Created($"/api/projects/{projectId}/html",
                View(await previews.CreateAsync(ProjectId.Parse(projectId), request, cancellation))));

        return api;
    }

    private static object View(HtmlArtifact a) => new { a.Id, projectId = a.ProjectId.Value, a.Model, a.Html, a.Sha256, a.CreatedUtc };

    private static byte[] Zip(IReadOnlyList<(string Path, byte[] Content)> files)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var stream = archive.CreateEntry(path, CompressionLevel.Optimal).Open();
                stream.Write(content);
            }
        }

        return output.ToArray();
    }
}
