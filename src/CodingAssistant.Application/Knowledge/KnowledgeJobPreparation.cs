using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Application.Knowledge;

/// <summary>
/// What a role run should be grounded in, when the owner would rather the Host chose it than list the
/// sources themselves. The language and version are the project's own target, by name; the purpose is
/// the role's and is not a caller's to pick.
/// </summary>
/// <param name="Limit">How many sources to pin, up to what one selection may put behind a purpose.</param>
public sealed record KnowledgeJobTarget(string Language, string Version, int Limit = 4,
    string? Framework = null, string? FrameworkVersion = null);

/// <param name="Sources">The owner's own pins, or empty when <paramref name="Documentation"/> decides.</param>
/// <param name="Documentation">A target for the Host to select against, instead of listing sources.</param>
public sealed record KnowledgeJobSelection(string RequestId, string Query,
    IReadOnlyList<KnowledgeSourceSelection> Sources, string? Confirmation,
    KnowledgeJobTarget? Documentation = null);

public sealed record KnowledgeJobPreview(KnowledgeJobGrant Grant, string Confirmation,
    DocumentationSelectionView? DocumentationSelection = null);

/// <summary>Shared preview/retrieval for the three ordinary engineering job roles.
/// The owning job workflow must independently admit the canonical work and check its durable grant.</summary>
public sealed class KnowledgeJobPreparation(IRoleKnowledgeRetrievalStore store, KnowledgeRetrievalService retrieval,
    IModelCatalog catalog, TimeProvider clock, IProjectStore projects, DocumentationSelectionService? documentation = null)
{
    public async Task<KnowledgeJobPreview> PreviewAsync(ProjectId projectId, AgentRole role, string workSha256,
        string model, string modelDigest, KnowledgeJobSelection selection, CancellationToken cancellation)
    {
        _ = HexId.Require(selection.RequestId);
        var project = await projects.FindAsync(projectId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (project.LanguageTargetDigest is null)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
        var purpose = Purpose(role);
        var scope = new RoleKnowledgeScope(role, purpose, workSha256, model, modelDigest);
        var (pinned, documentationSelection) = await PinsAsync(project, purpose, selection, cancellation);
        var request = new KnowledgeSearchRequest(selection.Query, pinned, null, scope.MaximumResults);
        // The same validation and current-index path as ordinary role retrieval; no model call.
        var preview = await retrieval.PreviewRoleAsync(projectId, scope, request, cancellation);
        var sources = await store.ReadRoleSelectedAsync(projectId, scope, request.Sources, cancellation);
        if (KnowledgeRetrievalService.ComputePreview(projectId, request, sources, scope) != preview ||
            await catalog.DigestAsync(preview.Model, cancellation) != preview.ModelDigest)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var grant = new KnowledgeJobGrant(projectId.Value, selection.RequestId, role, workSha256, model, modelDigest,
            preview.Model, preview.ModelDigest, selection.Query,
            sources.OrderBy(s => s.SourceId, StringComparer.Ordinal)
                .Select(s => new KnowledgeJobSourcePin(s.SourceId, s.Version, s.ApprovalSha256, s.IndexSha256!)).ToArray(),
            project.LanguageTargetDigest, project.FrameworkTargetDigest);
        grant.RequireSources(projectId, sources, clock.GetUtcNow());
        return new(grant, grant.Confirmation(), documentationSelection);
    }

    public async Task<RoleKnowledgeInvocation> RetrieveAsync(ProjectId projectId, KnowledgeJobGrant grant,
        string workSha256, string referenceId, string sourceSha256, Func<CancellationToken, Task> requireCurrent,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(requireCurrent);
        var project = await projects.FindAsync(projectId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        grant.RequireTarget(project);
        var scope = new RoleKnowledgeScope(grant.Role, grant.Purpose, workSha256, grant.Model, grant.ModelDigest);
        var request = new KnowledgeSearchRequest(grant.Query, Selections(grant), null, scope.MaximumResults);
        await RequireCurrentAsync(cancellation);
        var preview = await retrieval.PreviewRoleAsync(projectId, scope, request, cancellation);
        request = request with { Confirmation = preview.Confirmation };
        var search = await retrieval.SearchRoleAsync(projectId, scope, request, RequireCurrentAsync, cancellation);
        await RequireCurrentAsync(cancellation);
        var result = new RoleKnowledgeContext(projectId, scope, request, preview, search, referenceId)
        {
            CanonicalSourceSha256 = sourceSha256,
            TargetDigest = project.LanguageTargetDigest,
            FrameworkTargetDigest = project.FrameworkTargetDigest,
        };
        _ = result.Digest();
        return new RoleKnowledgeInvocation(result, RequireCurrentAsync);

        async Task RequireCurrentAsync(CancellationToken token)
        {
            await requireCurrent(token);
            var currentProject = await projects.FindAsync(projectId, token) ?? throw new DomainException(ErrorCode.NotFound);
            grant.RequireTarget(currentProject);
            var sources = await store.ReadRoleSelectedAsync(projectId, scope, request.Sources, token);
            grant.RequireSources(projectId, sources, clock.GetUtcNow());
            if (await catalog.DigestAsync(grant.EmbeddingModel, token) != grant.EmbeddingDigest ||
                await catalog.DigestAsync(grant.Model, token) != grant.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }
        }
    }

    /// <summary>
    /// The sources this preview will pin: the owner's own list, or the Host's selection against the
    /// version the project targets. One or the other, never both, because the owner's phrase approves
    /// exactly what was pinned and an ambiguous origin for that list is not something to confirm.
    /// Selection narrows to the role's own purpose and records what it decided, including deciding
    /// nothing: a project with no documentation for this role proceeds, as a run with no knowledge.
    /// </summary>
    private async Task<(IReadOnlyList<KnowledgeSourceSelection> Pins, DocumentationSelectionView? Selection)> PinsAsync(
        Project project, KnowledgePurpose purpose, KnowledgeJobSelection selection, CancellationToken cancellation)
    {
        if (selection.Documentation is not { } target)
        {
            return (selection.Sources, null);
        }

        if (selection.Sources is { Count: > 0 } || documentation is null ||
            !Enum.TryParse<DocumentationLanguage>(target.Language, ignoreCase: false, out var language) ||
            !Enum.IsDefined(language))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        DocumentationFramework? framework = null;
        string? frameworkVersion = null;
        if (project.FrameworkTarget is { } projectFramework)
        {
            if (target.Framework != projectFramework.Framework.ToString() ||
                target.FrameworkVersion != projectFramework.FrameworkVersion)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            framework = projectFramework.Framework;
            frameworkVersion = projectFramework.FrameworkVersion;
        }
        else if (target.Framework is not null || target.FrameworkVersion is not null)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var chosen = await documentation.SelectAsync(project.Id, language, target.Version, purpose, target.Limit,
            cancellation, framework, frameworkVersion);
        return chosen.Chosen.Count > 0
            ? ([.. chosen.Chosen.Select(entry => new KnowledgeSourceSelection(entry.SourceId, entry.Version,
                entry.ApprovalSha256))], chosen)
            : throw new DomainException(ErrorCode.DocumentationSelectionEmpty);
    }

    public static IReadOnlyList<KnowledgeSourceSelection> Selections(KnowledgeJobGrant grant) =>
        grant.Sources.Select(s => new KnowledgeSourceSelection(s.SourceId, s.Version, s.ApprovalSha256)).ToArray();

    private static KnowledgePurpose Purpose(AgentRole role) => role switch
    {
        AgentRole.SoftwareEngineer => KnowledgePurpose.Implementation,
        AgentRole.LeadSoftwareEngineer => KnowledgePurpose.IndependentLeadReview,
        AgentRole.QaEngineer => KnowledgePurpose.IndependentQaReview,
        _ => throw new DomainException(ErrorCode.AgentCapabilityDenied),
    };
}
