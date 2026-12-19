using CodingAssistant.Domain.Agents;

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
}
