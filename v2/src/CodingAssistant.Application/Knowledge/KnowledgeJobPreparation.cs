using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

public sealed record KnowledgeJobSelection(string RequestId, string Query,
    IReadOnlyList<KnowledgeSourceSelection> Sources, string? Confirmation);

public sealed record KnowledgeJobPreview(KnowledgeJobGrant Grant, string Confirmation);

/// <summary>Shared preview/retrieval for the three ordinary engineering job roles.
/// The owning job workflow must independently admit the canonical work and check its durable grant.</summary>
public sealed class KnowledgeJobPreparation(IRoleKnowledgeRetrievalStore store, KnowledgeRetrievalService retrieval,
    IModelCatalog catalog, TimeProvider clock)
{
    public async Task<KnowledgeJobPreview> PreviewAsync(ProjectId projectId, AgentRole role, string workSha256,
        string model, string modelDigest, KnowledgeJobSelection selection, CancellationToken cancellation)
    {
        _ = HexId.Require(selection.RequestId);
        var purpose = Purpose(role);
        var scope = new RoleKnowledgeScope(role, purpose, workSha256, model, modelDigest);
        var request = new KnowledgeSearchRequest(selection.Query, selection.Sources, null, scope.MaximumResults);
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
                .Select(s => new KnowledgeJobSourcePin(s.SourceId, s.Version, s.ApprovalSha256, s.IndexSha256!)).ToArray());
        grant.RequireSources(projectId, sources, clock.GetUtcNow());
        return new(grant, grant.Confirmation());
    }

    public async Task<RoleKnowledgeInvocation> RetrieveAsync(ProjectId projectId, KnowledgeJobGrant grant,
        string workSha256, string referenceId, string sourceSha256, Func<CancellationToken, Task> requireCurrent,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(requireCurrent);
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
        };
        _ = result.Digest();
        return new RoleKnowledgeInvocation(result, RequireCurrentAsync);

        async Task RequireCurrentAsync(CancellationToken token)
        {
            await requireCurrent(token);
            var sources = await store.ReadRoleSelectedAsync(projectId, scope, request.Sources, token);
            grant.RequireSources(projectId, sources, clock.GetUtcNow());
            if (await catalog.DigestAsync(grant.EmbeddingModel, token) != grant.EmbeddingDigest ||
                await catalog.DigestAsync(grant.Model, token) != grant.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }
        }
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
