using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Shared transaction-local verification. Never publishes or approves the canonical artifact itself.</summary>
internal static class EfRoleKnowledgeEvidence
{
    internal static async Task RequireAsync(AppDbContext db, RoleKnowledgeEvidence evidence,
        DateTimeOffset now, CancellationToken cancellation)
    {
        var context = evidence.Context;
        var receipt = context.Receipt();
        var receiptPayload = receipt.Payload();
        var leaseSource = receipt.SourceSha256;
        var scope = context.Scope;
        var sources = await EfKnowledgeRetrievalStore.ReadSelectedAsync(db, context.ProjectId,
            context.Request.Sources, cancellation, now, scope.Purpose);
        if (KnowledgeRetrievalService.ComputePreview(context.ProjectId, context.Request, sources, scope) != context.Preview ||
            sources.Any(s => s.Model != context.Search.Model || s.ModelDigest != context.Search.ModelDigest))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        foreach (var citation in context.Search.Citations)
        {
            var source = sources.SingleOrDefault(s => s.SourceId == citation.SourceId);
            if (source is null || source.Version != citation.Version || source.ApprovalSha256 != citation.ApprovalSha256 ||
                source.SourceSha256 != citation.SourceSha256 || source.IndexSha256 != citation.IndexSha256 ||
                !KnowledgeChunker.Split(context.ProjectId, source.SourceId, source.Text).Any(c =>
                    c.Offset == citation.Offset && c.TextSha256 == citation.TextSha256 && c.Text == citation.Text))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        var search = context.Search;
        var queryReference = "knowledge:" + KnowledgeRetrievalService.RoleQueryRequestId(context.Preview, HexId.Require(search.RoleQueryNonce));
        var actor = ActivityActors.From(scope.Role);
        if (!await db.InferenceLeases.AnyAsync(l => l.ProjectId == context.ProjectId &&
            l.Id == search.QueryLeaseId && l.Role == AgentRole.SolutionArchitect &&
            l.ReferenceId == queryReference && l.SourceSha256 == search.QuerySha256 &&
            l.Model == search.Model && l.ModelDigest == search.ModelDigest &&
            l.State == InferenceLeaseState.ResponseAccepted && l.ResponseSha256 != null &&
            db.ActivityEvents.Any(e => e.ProjectId == context.ProjectId && e.ReferenceType == "OllamaRequest" &&
                e.ReferenceId == l.Id && e.Kind == "OllamaResponseAccepted" && e.Actor == ActivityActor.SolutionArchitect &&
                e.Origin == ActivityOrigin.HostObservation && e.SourceSha256 == search.QuerySha256 && e.Model == search.Model), cancellation) ||
            !await db.InferenceLeases.AnyAsync(l => l.ProjectId == context.ProjectId &&
                l.Id == evidence.LeaseId && l.Role == scope.Role && l.ReferenceId == context.ReferenceId &&
                l.SourceSha256 == leaseSource && l.Model == scope.Model && l.ModelDigest == scope.ModelDigest &&
                l.State == InferenceLeaseState.ResponseAccepted && l.ResponseSha256 == evidence.ResponseSha256 &&
                db.ActivityEvents.Any(e => e.ProjectId == context.ProjectId && e.ReferenceType == "OllamaRequest" &&
                    e.ReferenceId == l.Id && e.Kind == "OllamaResponseAccepted" && e.Actor == actor &&
                    e.Origin == ActivityOrigin.HostObservation && e.SourceSha256 == leaseSource && e.Model == scope.Model &&
                    e.PayloadJson == receiptPayload), cancellation))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }
}
