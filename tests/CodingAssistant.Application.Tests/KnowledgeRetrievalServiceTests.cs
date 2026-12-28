using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Application.Tests;

public sealed class KnowledgeRetrievalServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private const string Model = "embed:fixture";
    private static readonly string ModelDigest = Sha256Hex.Of("react embedding model").Value;

    [Fact]
    public async Task React_documentation_uses_the_project_language_version_and_preserves_framework_citation()
    {
        var project = Project.Create(HexId.New(), "React project", "Use approved React guidance.", Now);
        project.SetLanguageTarget(new ProjectLanguageTarget(DocumentationLanguage.JavaScript, "ES2024", "Node",
            DocumentationStability.Stable), 1);
        project.SetFrameworkTarget(new ProjectFrameworkTarget(DocumentationFramework.React, "19.3.1"), 2);
        var source = Source(project.Id);
        var projects = new FakeProjectStore();
        projects.Add(project);
        var request = new KnowledgeSearchRequest("useEffect dependencies",
            [new(source.SourceId, source.Version, source.ApprovalSha256)], null, 1);
        var service = new KnowledgeRetrievalService(new RetrievalStore(source),
            new FixtureEmbedding(), new FixedCatalog(Model, ModelDigest), projects);

        var preview = await service.PreviewAsync(project.Id, request, CancellationToken.None);
        var result = await service.SearchAsync(project.Id, request with { Confirmation = preview.Confirmation },
            CancellationToken.None);

        var citation = Assert.Single(result.Citations);
        Assert.Equal(KnowledgeCitationKind.OfficialDocumentation, citation.Kind);
        Assert.Equal("19.3.1", citation.Documentation!.DocumentVersion);
        Assert.Equal(DocumentationFramework.React, citation.Documentation.Framework);
        Assert.Equal("19.3.1", citation.Documentation.FrameworkVersion);
        Assert.Equal(DocumentationLanguage.JavaScript, result.Diagnostics!.Language);
        Assert.Equal("ES2024", result.Diagnostics.LanguageVersion);
        Assert.Equal(DocumentationFramework.React, result.Diagnostics.Framework);
        Assert.Equal("19.3.1", result.Diagnostics.FrameworkVersion);
    }

    [Fact]
    public async Task TypeScript_documentation_is_excluded_when_the_project_target_version_differs()
    {
        var project = Project.Create(HexId.New(), "TypeScript project", "Use approved TypeScript guidance.", Now);
        project.SetLanguageTarget(new ProjectLanguageTarget(DocumentationLanguage.TypeScript, "5.8", "Node",
            DocumentationStability.Stable), 1);
        var source = Source(project.Id, "typescript-handbook", "5.9",
            "https://www.typescriptlang.org/docs/handbook/2/mapped-types.html", "Apache License 2.0");
        var projects = new FakeProjectStore();
        projects.Add(project);
        var request = new KnowledgeSearchRequest("TypeScript mapped types",
            [new(source.SourceId, source.Version, source.ApprovalSha256)], null, 1);
        var service = new KnowledgeRetrievalService(new RetrievalStore(source),
            new FixtureEmbedding(), new FixedCatalog(Model, ModelDigest), projects);

        var preview = await service.PreviewAsync(project.Id, request, CancellationToken.None);
        var result = await service.SearchAsync(project.Id, request with { Confirmation = preview.Confirmation },
            CancellationToken.None);

        Assert.Empty(result.Citations);
        Assert.Equal(DocumentationLanguage.TypeScript, result.Diagnostics!.Language);
        Assert.Equal("5.8", result.Diagnostics.LanguageVersion);
        Assert.True(result.Diagnostics.DocumentationFilterApplied);
    }

    [Fact]
    public async Task TypeScript_documentation_keeps_the_exact_official_guide_citation()
    {
        var project = Project.Create(HexId.New(), "TypeScript project", "Use approved TypeScript guidance.", Now);
        project.SetLanguageTarget(new ProjectLanguageTarget(DocumentationLanguage.TypeScript, "5.9", "Node",
            DocumentationStability.Stable), 1);
        var source = Source(project.Id, "typescript-handbook", "5.9",
            "https://www.typescriptlang.org/docs/handbook/2/mapped-types.html", "Apache License 2.0");
        var projects = new FakeProjectStore();
        projects.Add(project);
        var request = new KnowledgeSearchRequest("TypeScript mapped types",
            [new(source.SourceId, source.Version, source.ApprovalSha256)], null, 1);
        var service = new KnowledgeRetrievalService(new RetrievalStore(source),
            new FixtureEmbedding(), new FixedCatalog(Model, ModelDigest), projects);

        var preview = await service.PreviewAsync(project.Id, request, CancellationToken.None);
        var result = await service.SearchAsync(project.Id, request with { Confirmation = preview.Confirmation },
            CancellationToken.None);

        var citation = Assert.Single(result.Citations);
        Assert.Equal(KnowledgeCitationKind.OfficialDocumentation, citation.Kind);
        Assert.Equal("typescript-handbook", citation.Documentation!.ProfileId);
        Assert.Equal("OfficialGuide", citation.Documentation.Authority);
        Assert.Equal("TypeScript", citation.Documentation.Language);
        Assert.Equal("5.9", citation.Documentation.DocumentVersion);
        Assert.Null(citation.Documentation.Framework);
        Assert.True(result.Diagnostics!.DocumentationFilterApplied);
    }

    private static KnowledgeSourceVersion Source(ProjectId projectId,
        string profileId = "react-best-practices", string documentVersion = "19.3.1",
        string url = "https://react.dev/reference/react/useEffect", string? license = null)
    {
        var text = profileId == "typescript-handbook"
            ? "TypeScript mapped types guidance."
            : "React useEffect dependencies guidance.";
        var profile = DocumentationSourceRegistry.Find(profileId);
        var snapshot = Sha256Hex.Of("react snapshot").Value;
        var draft = new KnowledgeSourceDraft(projectId, HexId.New(), 0, null, "React guidance", text, Model,
            ModelDigest, new KnowledgeProvenance(KnowledgeOrigin.AuthoritativeDocumentation,
                KnowledgeClaim.Reference, url,
                documentVersion + " @ " + Sha256Hex.Of("documentation page").Value[..16] + " (" + profileId + " v1)",
                license ?? profile.License, DateOnly.FromDateTime(Now.UtcDateTime),
                DateOnly.FromDateTime(Now.UtcDateTime.AddDays(DocumentationApproval.ReviewDays)),
                "Approved documentation guidance.", [KnowledgePurpose.Implementation],
                [new KnowledgeEvidencePointer(1, Sha256Hex.Of("read event").Value)], snapshot));
        var source = KnowledgeSourceVersion.Approve(draft, KnowledgeSourceApproval.Preview(draft).Confirmation, Now);
        var requestId = HexId.New();
        source.BeginIndex(requestId, KnowledgeIndexProtocol.Confirmation(source, requestId), Now);
        var chunk = KnowledgeChunker.Split(projectId, source.SourceId, text).Single();
        var vector = new[] { 1f, .25f };
        source.PublishIndex(requestId, [new KnowledgeIndexEntry(chunk.Offset, chunk.TextSha256,
            KnowledgeIndexProtocol.ChunkRequestId(source, chunk), HexId.New(),
            KnowledgeIndexProtocol.VectorHash(vector), vector)], Now);
        return source;
    }

    private sealed class RetrievalStore(KnowledgeSourceVersion source) : IKnowledgeRetrievalStore
    {
        public Task<IReadOnlyList<KnowledgeSourceVersion>> ReadSelectedAsync(ProjectId projectId,
            IReadOnlyList<KnowledgeSourceSelection> selection, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<KnowledgeSourceVersion>>([source]);

        public Task<IReadOnlyList<ActivityEvent>> ReadUsageAsync(ProjectId projectId,
            string proposalSha256, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<ActivityEvent>>([]);
    }

    private sealed class FixtureEmbedding : IKnowledgeEmbedding
    {
        public async Task<KnowledgeEmbeddingResult> EmbedAsync(ProjectId projectId, string requestId, string input,
            string inputSha256, string model, string modelDigest, Func<CancellationToken, Task> requireCurrent,
            CancellationToken cancellation)
        {
            await requireCurrent(cancellation);
            var vector = new[] { 1f, .25f };
            return new(vector, HexId.New(), modelDigest, inputSha256, KnowledgeIndexProtocol.VectorHash(vector));
        }
    }

    private sealed class FixedCatalog(string model, string digest) : IModelCatalog
    {
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<string>>([model]);

        public Task<string?> DigestAsync(string requestedModel, CancellationToken cancellation) =>
            Task.FromResult<string?>(requestedModel == model ? digest : null);
    }
}
