using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

/// <summary>Matches a review result with the reply that was accepted for it.</summary>
public static class CoordinatedReviewEvidence
{
    public static CoordinationLeadFileEvidence RequireAccepted(this CoordinationLeadInvocation invocation, LeadReviewResult result) =>
        invocation.RequireAccepted(AgentRole.LeadSoftwareEngineer, result.ResponseSha256, CanonicalJson.Hash(result.Assessment).Value);

    public static CoordinationLeadFileEvidence RequireAccepted(this CoordinationLeadInvocation invocation, QaReviewResult result) =>
        invocation.RequireAccepted(AgentRole.QaEngineer, result.ResponseSha256, CanonicalJson.Hash(result.Assessment).Value);

    public static ReviewedSource ReviewedSource(this LeadReviewRequest request) =>
        new(request.ProjectId, request.Plan, request.Architecture, request.File, request.Files);
}
