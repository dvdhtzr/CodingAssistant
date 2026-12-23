using System.Text;
using CodingAssistant.Application.Atlas;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// Opening a public GitHub commit as a project, the facts the host reads from it, and the owner-started guide to it.
/// Imported source is only read. Nothing here builds, runs or changes it.
/// </summary>
public static class ProjectGuideEndpoints
{
    public sealed record V9OpenedGitHubProject(string ProjectId, AtlasImportedRepository Import);

    public sealed record V9NewestGitHubCommit(string RepositoryUrl, string CommitSha);

    public sealed record V9GuideStatement(string Text, string Path, int StartLine, int EndLine);

    /// <summary>One part of the guide. <c>LeftOut</c> counts statements whose place did not check out.</summary>
    public sealed record V9GuideSection(string Kind, string Heading, bool Answered, int LeftOut, IReadOnlyList<V9GuideStatement> Statements);

    public sealed record V9ProjectGuide(string Id, string Status, string? ErrorCode, string? JobId, string Model, string CreatedUtc,
        string UpdatedUtc, IReadOnlyList<V9GuideSection> Sections);

    public sealed record V9RunPart(string Name, string Role, string Tool, int Packages, string? Build, string? Test, string? Start,
        int? Port, IReadOnlyList<RunNote> Notes, string Path, int Line);

    /// <summary>How the project would be built, tested and started, read from its text. Nothing was run.</summary>
    public sealed record V9RunPlan(string Outlook, int TotalParts, IReadOnlyList<V9RunPart> Parts, IReadOnlyList<RunNote> Notes);

    public sealed record V9ProjectGuidePage(AtlasImportedRepository Import, ProjectFacts Facts, V9RunPlan Run, IReadOnlyList<string> LeftOut,
        int SectionCount, V9ProjectGuide? Guide);

    public static RouteGroupBuilder MapProjectGuideEndpoints(this RouteGroupBuilder api)
    {
        const string guide = "/projects/{projectId}/atlas-imports/{importId}/guide";

        api.MapGet("/github/newest-commit", async (string? repositoryUrl, AtlasImportService atlas, CancellationToken cancellation) =>
        {
            var commit = await atlas.NewestAsync(repositoryUrl, cancellation);
            return Results.Ok(new V9NewestGitHubCommit(commit.RepositoryUrl, commit.Commit));
        })
            .WithName("V9NewestGitHubCommit").Produces<V9NewestGitHubCommit>();

        api.MapPost("/projects/open-github", async (OpenGitHubProjectRequest request, AtlasImportService atlas,
            CancellationToken cancellation) =>
        {
            var import = await atlas.OpenAsync(request, cancellation);
            return Results.Ok(new V9OpenedGitHubProject(import.ProjectId.Value, AtlasImportEndpoints.View(import)));
        })
            .WithName("V9OpenGitHubProject").Produces<V9OpenedGitHubProject>();

        api.MapGet(guide, async (string projectId, string importId, ProjectGuideService guides, CancellationToken cancellation) =>
            Results.Ok(View(await guides.ReadAsync(ProjectId.Parse(projectId), importId, cancellation))))
            .WithName("V9ProjectGuide").Produces<V9ProjectGuidePage>();

        api.MapPost(guide, async (string projectId, string importId, StartProjectGuideRequest request, ProjectGuideService guides,
            CancellationToken cancellation) =>
            Results.Ok(View(await guides.StartAsync(ProjectId.Parse(projectId), importId, request, cancellation))))
            .WithName("V9StartProjectGuide").Produces<V9ProjectGuidePage>();

        api.MapPost(guide + "/{guideId}/cancel", async (string projectId, string importId, string guideId, ProjectGuideService guides,
            CancellationToken cancellation) =>
            Results.Ok(View(await guides.CancelAsync(ProjectId.Parse(projectId), importId, guideId, cancellation))))
            .WithName("V9CancelProjectGuide").Produces<V9ProjectGuidePage>();

        api.MapGet(guide + "/{guideId}/markdown", async (string projectId, string importId, string guideId, ProjectGuideService guides,
            CancellationToken cancellation) =>
            Results.File(Encoding.UTF8.GetBytes(await guides.MarkdownAsync(ProjectId.Parse(projectId), importId, guideId, cancellation)),
                "text/markdown", "project-guide.md"))
            .WithName("V9ProjectGuideMarkdown").Produces<string>(contentType: "text/markdown");

        return api;
    }

    private static V9ProjectGuidePage View(ProjectGuidePage page) => new(AtlasImportEndpoints.View(page.Import), page.Facts,
        View(page.Run), page.Diagnostics, Enum.GetValues<GuideSectionKind>().Length, page.Guide is { } g ? View(g) : null);

    private static V9RunPlan View(RunPlan plan) => new(plan.Outlook.ToString(), plan.TotalParts,
        [.. plan.Parts.Select(p => new V9RunPart(p.Name, p.Role.ToString(), p.Tool, p.Packages, p.Build, p.Test, p.Start, p.Port, p.Notes,
            p.Path, p.Line))], plan.Notes);

    private static V9ProjectGuide View(ProjectGuide g) => new(g.Id, g.Status.ToString(), g.ErrorCode, g.JobId?.Value, g.Model,
        g.CreatedUtc.UtcDateTime.ToString("O"), g.UpdatedUtc.UtcDateTime.ToString("O"),
        [.. g.Sections.Select(s => new V9GuideSection(s.Kind.ToString(), GuideRules.Heading(s.Kind), s.Answered, s.LeftOut,
            [.. s.Statements.Select(x => new V9GuideStatement(x.Text, x.Path, x.StartLine, x.EndLine))]))]);
}
