using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.KnowledgeWorkflows;

/// <summary>Opt-in knowledge-assisted architecture recommendation; canonical planning proposal and owner review remain unchanged.</summary>
public sealed class KnowledgeArchitectureService(ProjectService projects, IPlanningStore planning,
    KnowledgeRetrievalService retrieval, RoleModelService roles, IModelCatalog catalog,
    IKnowledgeArchitect architect, IActivityNotifier notifier, TimeProvider clock)
{
    public async Task<KnowledgeArchitecturePreview> PreviewAsync(ProjectId projectId,
        KnowledgeArchitectureRequest request, CancellationToken cancellation)
    {
        if (!ArchitectureDecision.IsTopic(request.Topic) || request.ExpectedRevision < 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var project = await projects.GetAsync(projectId, cancellation);
        var state = await planning.LoadAsync(projectId, cancellation);
        _ = state.RequireApprovedSpecification(request.SpecificationVersion, request.SpecificationSha256);
        state.RequireDecisionRevision(request.Topic, request.ExpectedRevision);
        var model = await roles.InstalledAsync(projectId, AgentRole.SolutionArchitect, cancellation);
        var digest = await catalog.DigestAsync(model, cancellation);
        if (!Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var search = await retrieval.PreviewAsync(projectId, SearchRequest(request, null), cancellation);
        var binding = CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-architecture-v1",
            projectId = projectId.Value,
            objectiveSha256 = Sha256Hex.Of(project.Objective).Value,
            request.Topic,
            request.ExpectedRevision,
            request.SpecificationVersion,
            request.SpecificationSha256,
            model,
            digest,
            search.Confirmation,
        }).Value;
        return new("RECOMMEND WITH KNOWLEDGE " + binding, model, digest!, search);
    }

    public async Task<ArchitectureDecision> RecommendAsync(ProjectId projectId, KnowledgeArchitectureRequest request,
        CancellationToken cancellation)
    {
        var preview = await PreviewAsync(projectId, request, cancellation);
        if (request.Confirmation != preview.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var search = await retrieval.SearchAsync(projectId, SearchRequest(request, preview.Search.Confirmation), cancellation);
        if (search.Citations.Count == 0)
        {
            throw new DomainException(ErrorCode.InvalidState); // Never silently pretend knowledge was used.
        }

        await RequireCurrentAsync(cancellation);
        var project = await projects.GetAsync(projectId, cancellation);
        var specification = (await planning.LoadAsync(projectId, cancellation))
            .RequireApprovedSpecification(request.SpecificationVersion, request.SpecificationSha256);
        var reference = "knowledge-architecture:" + HexId.New();
        var contextSha256 = CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-architecture-context-v1",
            preview.Confirmation,
            search.QueryLeaseId,
            citations = search.Citations.Select(c => new
            {
                c.SourceId,
                c.Version,
                c.ApprovalSha256,
                c.IndexSha256,
                c.Offset,
                c.TextSha256
            }),
        }).Value;
        var reply = await architect.RecommendAsync(new KnowledgeArchitectCall(
            new SolutionArchitectRequest(projectId, preview.ArchitectModel, request.Topic, project.Objective,
                specification.Content, reference), preview.ArchitectModelDigest, contextSha256, request.Query, search.Citations,
            RequireCurrentAsync), cancellation);

        await RequireCurrentAsync(cancellation);
        var receipt = reply.Receipt;
        var evidence = new KnowledgeProposalEvidence(request.Sources, search, contextSha256, reference,
            preview.ArchitectModel, preview.ArchitectModelDigest, receipt.LeaseId, receipt.ResponseSha256);
        var proposal = new ArchitectureProposal(request.Topic, request.ExpectedRevision, request.SpecificationVersion,
            request.SpecificationSha256, reply.Recommendation.RecommendedOptionId, reply.Recommendation.Rationale,
            reply.Recommendation.Options);
        var decision = await planning.UpdateWithKnowledgeAsync(projectId, evidence, current =>
        {
            var now = clock.GetUtcNow();
            var saved = current.ProposeDecision(proposal, ErrorCode.ModelOutputRejected, now);
            var events = new List<ActivityEvent>
            {
                ActivityEvent.Create(projectId, "ArchitectureProposalSaved", now, new ActivityDetails(
                    ActivityActor.SolutionArchitect, ActivityActor.HumanOwner, "ArchitectureDecision", saved.ProposalSha256,
                    saved.Revision, Model: preview.ArchitectModel)),
                ActivityEvent.Create(projectId, "KnowledgeArchitectureContextUsed", now, new ActivityDetails(
                    ActivityActor.SolutionArchitect, ReferenceType: "ArchitectureDecision",
                    ReferenceId: saved.ProposalSha256, SourceSha256: contextSha256, Model: preview.ArchitectModel,
                    PayloadJson: JsonSerializer.Serialize(new { search.QuerySha256, search.QueryLeaseId,
                        receipt.LeaseId, receipt.ModelDigest, receipt.ResponseSha256, count = search.Citations.Count }))),
            };
            for (var index = 0; index < search.Citations.Count; index++)
            {
                var citation = search.Citations[index];
                events.Add(ActivityEvent.Create(projectId, "KnowledgeArchitectureCitation", now, new ActivityDetails(
                    ActivityActor.SolutionArchitect, ReferenceType: "ArchitectureDecision",
                    ReferenceId: saved.ProposalSha256, SourceSha256: citation.SourceSha256, Model: preview.ArchitectModel,
                    PayloadJson: JsonSerializer.Serialize(new
                    {
                        citationId = "K" + (index + 1),
                        citation.SourceId,
                        citation.Version,
                        citation.ApprovalSha256,
                        citation.IndexSha256,
                        citation.Offset,
                        citation.TextSha256
                    }))));
            }

            return (saved, (IReadOnlyList<ActivityEvent>)events);
        }, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        return decision;

        async Task RequireCurrentAsync(CancellationToken token)
        {
            if (await PreviewAsync(projectId, request, token) != preview)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
    }

    private static KnowledgeSearchRequest SearchRequest(KnowledgeArchitectureRequest request, string? confirmation) =>
        new(request.Query, request.Sources, confirmation);
}
