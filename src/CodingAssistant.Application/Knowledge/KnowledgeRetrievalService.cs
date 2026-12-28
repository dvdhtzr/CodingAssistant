using System.Text;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>Explicitly selected current, published project knowledge. No implicit corpus or provider fallback.</summary>
public sealed class KnowledgeRetrievalService(IKnowledgeRetrievalStore store, IKnowledgeEmbedding embeddings,
    IModelCatalog catalog, IProjectStore projects, IRoleKnowledgeRetrievalStore? roleStore = null)
{
    public const int MaximumQueryCharacters = 2_000;
    public const int MaximumSources = 16;

    public async Task<KnowledgeSearchPreview> PreviewAsync(ProjectId projectId, KnowledgeSearchRequest request,
        CancellationToken cancellation)
    {
        var sources = await ReadAsync(projectId, request, cancellation);
        _ = await TargetAsync(projectId, cancellation);
        return ComputePreview(projectId, request, sources);
    }

    public Task<KnowledgeSearchResult> SearchAsync(ProjectId projectId, KnowledgeSearchRequest request,
        CancellationToken cancellation) => SearchCoreAsync(projectId, request, null, null, cancellation);

    public async Task<KnowledgeSearchPreview> PreviewRoleAsync(ProjectId projectId, RoleKnowledgeScope scope,
        KnowledgeSearchRequest request, CancellationToken cancellation)
    {
        scope.Require();
        await RequireRoleModelAsync(scope, cancellation);
        var sources = await ReadAsync(projectId, request, cancellation, scope);
        _ = await TargetAsync(projectId, cancellation);
        return ComputePreview(projectId, request, sources, scope);
    }

    /// <summary>The calling workflow must check its canonical work binding before and after retrieval.
    /// An exact preview is distinct from ordinary owner search and other role/work identities.</summary>
    public Task<KnowledgeSearchResult> SearchRoleAsync(ProjectId projectId, RoleKnowledgeScope scope,
        KnowledgeSearchRequest request, Func<CancellationToken, Task> requireWork, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(requireWork);
        scope.Require();
        return SearchCoreAsync(projectId, request, scope, requireWork, cancellation);
    }

    private async Task<KnowledgeSearchResult> SearchCoreAsync(ProjectId projectId, KnowledgeSearchRequest request,
        RoleKnowledgeScope? scope, Func<CancellationToken, Task>? requireWork, CancellationToken cancellation)
    {
        await RequireWorkAsync(cancellation);
        var target = await TargetAsync(projectId, cancellation);
        var sources = await ReadAsync(projectId, request, cancellation, scope);
        var preview = ComputePreview(projectId, request, sources, scope);
        if (request.Confirmation != preview.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (await catalog.DigestAsync(preview.Model, cancellation) != preview.ModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var nonce = HexId.New();
        var requestId = scope is null ? nonce : RoleQueryRequestId(preview, nonce);
        var result = await embeddings.EmbedAsync(projectId, requestId, request.Query, preview.QuerySha256,
            preview.Model, preview.ModelDigest, RequireCurrentAsync, cancellation);
        if (result.InputSha256 != preview.QuerySha256 || result.ModelDigest != preview.ModelDigest ||
            !HexId.IsValid(result.LeaseId) || result.VectorSha256 != KnowledgeIndexProtocol.VectorHash(result.Vector))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        // Re-read the exact approved indexes after inference, rather than ranking stale snapshots.
        await RequireWorkAsync(cancellation);
        var current = await ReadAsync(projectId, request, cancellation, scope);
        RequireSame(current);
        var candidates = current.SelectMany(source =>
        {
            var chunks = KnowledgeChunker.Split(projectId, source.SourceId, source.Text);
            var metadata = RankingMetadata(source, target.Language.LanguageVersion);
            return chunks.Zip(source.ReadIndex(), (chunk, entry) =>
                new EmbeddedKnowledgeChunk(chunk, source.ModelDigest, entry.Vector, metadata));
        }).ToArray();
        var byId = current.ToDictionary(s => s.SourceId, StringComparer.Ordinal);
        var documentationOnly = current.All(source => source.Origin == KnowledgeOrigin.AuthoritativeDocumentation);
        var matches = KnowledgeRanking.RankHybrid(projectId, preview.ModelDigest, result.Vector, request.Query, candidates,
            request.Limit, scope?.CharacterBudget ?? KnowledgeRanking.MaximumContextCharacters,
            documentationOnly ? target.Language.Language : null,
            documentationOnly ? target.Language.LanguageVersion : null, null,
            documentationOnly ? target.Framework?.Framework : null,
            documentationOnly ? target.Framework?.FrameworkVersion : null);
        var citations = matches.Select(match =>
        {
            var source = byId[match.Chunk.SourceId];
            return new KnowledgeCitation(source.SourceId, source.Version, source.Title, source.SourceSha256,
                source.ApprovalSha256, source.IndexSha256!, match.Chunk.Offset, match.Chunk.TextSha256,
                match.Chunk.Text, match.Similarity)
            {
                Kind = CitationKind(source),
                Documentation = Documentation(source),
            };
        }).ToArray();
        cancellation.ThrowIfCancellationRequested();
        var filtered = documentationOnly;
        var diagnostics = new KnowledgeRetrievalDiagnostics("hybrid-rrf-v1",
            filtered ? target.Language.Language : null, filtered ? target.Language.LanguageVersion : null,
            current.Count, candidates.Length, citations.Length, citations.Sum(citation => citation.Text.Length), filtered,
            target.Framework?.Framework, target.Framework?.FrameworkVersion)
            .Require();
        return new(preview.QuerySha256, preview.Model, preview.ModelDigest, result.LeaseId, citations)
        {
            RoleQueryNonce = scope is null ? null : nonce,
            Diagnostics = diagnostics,
        };

        void RequireSame(IReadOnlyList<KnowledgeSourceVersion> selected)
        {
            if (ComputePreview(projectId, request, selected, scope) != preview)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        async Task RequireCurrentAsync(CancellationToken token)
        {
            await RequireWorkAsync(token);
            RequireSame(await ReadAsync(projectId, request, token, scope));
        }

        async Task RequireWorkAsync(CancellationToken token)
        {
            if (scope is not null)
            {
                await RequireRoleModelAsync(scope, token);
                await requireWork!(token);
            }
        }
    }

    private async Task RequireRoleModelAsync(RoleKnowledgeScope scope, CancellationToken cancellation)
    {
        if (await catalog.DigestAsync(scope.Model, cancellation) != scope.ModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
    }

    private async Task<(ProjectLanguageTarget Language, ProjectFrameworkTarget? Framework)> TargetAsync(
        ProjectId projectId, CancellationToken cancellation)
    {
        var project = await projects.FindAsync(projectId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        return ((project.LanguageTarget ?? throw new DomainException(ErrorCode.SourceChanged)).Require(),
            project.FrameworkTarget?.Require());
    }

    private async Task<IReadOnlyList<KnowledgeSourceVersion>> ReadAsync(ProjectId projectId,
        KnowledgeSearchRequest request, CancellationToken cancellation, RoleKnowledgeScope? scope = null)
    {
        _ = ProjectId.Parse(projectId.Value);
        if (string.IsNullOrWhiteSpace(request.Query) || request.Query.Length > MaximumQueryCharacters ||
            request.Sources is null || request.Sources.Count is < 1 or > MaximumSources ||
            request.Limit < 1 || request.Limit > (scope?.MaximumResults ?? KnowledgeRanking.MaximumResults) ||
            request.Sources.Any(s => s is null || !HexId.IsValid(s.SourceId) || s.Version < 1 ||
                !Sha256Hex.IsValid(s.ApprovalSha256)) ||
            request.Sources.Select(s => s.SourceId).Distinct(StringComparer.Ordinal).Count() != request.Sources.Count)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        try
        {
            _ = new UTF8Encoding(false, true).GetByteCount(request.Query);
        }
        catch (EncoderFallbackException)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (scope is null)
        {
            return await store.ReadSelectedAsync(projectId, request.Sources, cancellation);
        }

        if (roleStore is null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return await roleStore.ReadRoleSelectedAsync(projectId, scope, request.Sources, cancellation);
    }

    /// <summary>
    /// What this source is, when it is documentation the owner approved: read back from its own
    /// provenance and the profile that produced it, never from a caller. A source whose reference
    /// cannot be read back carries no label rather than a guessed one.
    /// </summary>
    private static DocumentationCitation? Documentation(KnowledgeSourceVersion source)
    {
        if (source.Origin != KnowledgeOrigin.AuthoritativeDocumentation || source.ProvenanceJson is not { } json)
        {
            return null;
        }

        try
        {
            var reference = DocumentationApproval.Reference(KnowledgeCuration.Read(json));
            var profile = DocumentationSourceRegistry.Find(reference.ProfileId);
            return new DocumentationCitation(profile.Authority.ToString(), profile.Language.ToString(),
                reference.DocumentVersion, reference.Locator, reference.SnapshotSha256,
                profile.Framework, profile.FrameworkVersion, profile.ProfileId, profile.Digest(),
                DocumentationSourceRegistry.Digest());
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private static KnowledgeCitationKind CitationKind(KnowledgeSourceVersion source) => source.Origin switch
    {
        KnowledgeOrigin.AuthoritativeDocumentation => KnowledgeCitationKind.OfficialDocumentation,
        KnowledgeOrigin.InstitutionalLearning => KnowledgeCitationKind.InstitutionalLearning,
        _ => KnowledgeCitationKind.ProjectReference,
    };

    private static KnowledgeRankingMetadata? RankingMetadata(KnowledgeSourceVersion source,
        string languageVersion)
    {
        var documentation = Documentation(source);
        return documentation is null ||
            !Enum.TryParse<DocumentationLanguage>(documentation.Language, out var language) ||
            !Enum.TryParse<DocumentationAuthority>(documentation.Authority, out var authority)
            ? null
            : new KnowledgeRankingMetadata(language,
                documentation.Framework is null ? documentation.DocumentVersion : languageVersion, authority,
                documentation.Framework, documentation.FrameworkVersion);
    }

    public static string RoleQueryRequestId(KnowledgeSearchPreview preview, string nonce)
    {
        _ = HexId.Require(nonce);
        if (!preview.Confirmation.StartsWith("SEARCH ROLE KNOWLEDGE ", StringComparison.Ordinal))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        _ = Sha256Hex.Parse(preview.Confirmation["SEARCH ROLE KNOWLEDGE ".Length..]);
        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-role-knowledge-query-v1",
            preview.Confirmation,
            nonce,
        }).Value[..HexId.Length];
    }

    /// <summary>Pure identity calculation over selected sources; not an authorization check.</summary>
    public static KnowledgeSearchPreview ComputePreview(ProjectId projectId, KnowledgeSearchRequest request,
        IReadOnlyList<KnowledgeSourceVersion> sources, RoleKnowledgeScope? scope = null)
    {
        if (sources.Count != request.Sources.Count || sources.Count == 0)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var model = sources[0].Model;
        var digest = sources[0].ModelDigest;
        if (sources.Any(s => s.ProjectId != projectId || !s.IsAuthorized || s.IndexState != KnowledgeIndexState.Published ||
            s.IndexSha256 is null || s.Model != model || s.ModelDigest != digest ||
            !request.Sources.Any(selected => selected.SourceId == s.SourceId && selected.Version == s.Version &&
                selected.ApprovalSha256 == s.ApprovalSha256)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var querySha256 = Sha256Hex.Of(request.Query).Value;
        var binding = CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-search-v1",
            projectId = projectId.Value,
            querySha256,
            request.Limit,
            model,
            digest,
            sources = sources.OrderBy(s => s.SourceId, StringComparer.Ordinal)
                .Select(s => new { s.SourceId, s.Version, s.ApprovalSha256, s.IndexSha256 }),
        }).Value;
        if (scope is null)
        {
            return new("SEARCH KNOWLEDGE " + binding, querySha256, model, digest);
        }

        var roleBinding = CanonicalJson.Hash(new
        {
            protocol = "codingassistant-role-knowledge-search-v1",
            search = binding,
            scope,
            scope.CharacterBudget,
        }).Value;
        return new("SEARCH ROLE KNOWLEDGE " + roleBinding, querySha256, model, digest);
    }
}
