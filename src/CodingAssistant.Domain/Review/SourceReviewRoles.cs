using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

/// <summary>The existing durable job kind is the immutable discriminator for the shared review ledger.</summary>
public static class SourceReviewRoles
{
    public static string JobKind(AgentRole role) => role switch
    {
        AgentRole.LeadSoftwareEngineer => "review.lead",
        AgentRole.QaEngineer => "review.qa",
        _ => throw new DomainException(ErrorCode.InvalidAgentRole),
    };

    public static string Prefix(AgentRole role) => role switch
    {
        AgentRole.LeadSoftwareEngineer => "Lead",
        AgentRole.QaEngineer => "Qa",
        _ => throw new DomainException(ErrorCode.InvalidAgentRole),
    };

    public static AgentRole FromJobKind(string kind) => kind switch
    {
        "review.lead" => AgentRole.LeadSoftwareEngineer,
        "review.qa" => AgentRole.QaEngineer,
        _ => throw new DomainException(ErrorCode.InvalidState),
    };

    /// <summary>Names one reviewed file in the inference records of one review.</summary>
    public static string ReferenceFor(JobId id, string path, AgentRole role = AgentRole.LeadSoftwareEngineer) =>
        (role == AgentRole.QaEngineer ? "qa-review:" : "lead-review:") + id.Value + ":" + Sha256Hex.Of(path).Value;
}
