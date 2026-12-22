using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Planning;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.KnowledgeWorkflows;

public sealed record KnowledgeRequirementsRequest(int ExpectedSequence, string? Model, string Query,
    IReadOnlyList<KnowledgeSourceSelection> Sources, string? Confirmation);

public sealed record KnowledgePlanRequest(int SpecificationVersion, string SpecificationSha256,
    string ArchitectureSha256, int ExpectedRevision, string Query,
    IReadOnlyList<KnowledgeSourceSelection> Sources, string? Confirmation);

public sealed record RoleWorkKnowledgePreview(RoleKnowledgeScope Scope, KnowledgeSearchPreview Search);

public sealed record RoleKnowledgeAgentReply<T>(T Value, AcceptedAgentReply Receipt);

public interface IRoleKnowledgePlanningAgent
{
    Task<RoleKnowledgeAgentReply<string>> DraftAsync(ProductOwnerRequest request, RoleKnowledgeContext context,
        Func<CancellationToken, Task> requireCurrent, CancellationToken cancellation);

    Task<RoleKnowledgeAgentReply<ImplementationOutline>> PlanAsync(TechnicalLeadRequest request, RoleKnowledgeContext context,
        Func<CancellationToken, Task> requireCurrent, CancellationToken cancellation);
}

/// <summary>Canonical state bindings, computed by host from durable work, not caller-supplied hashes.</summary>
public static class RoleKnowledgeWorkIdentity
{
    public static string Requirements(ProjectId projectId, string objective, Interview interview, string model) =>
        CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-requirements-work-v1",
            projectId = projectId.Value,
            objectiveSha256 = Sha256Hex.Of(objective).Value,
            model,
            interview.LastSequence,
            messages = interview.Messages.Select(m => new { m.Sequence, m.Speaker, m.Content, m.Choice }),
            previous = interview.LatestSpecification is { } previous
                ? new { previous.Version, previous.Sha256, previous.Status } : null,
        }).Value;

    public static string Plan(ProjectId projectId, string objective, KnowledgePlanRequest request, string model) =>
        CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-plan-work-v1",
            projectId = projectId.Value,
            objectiveSha256 = Sha256Hex.Of(objective).Value,
            model,
            request.SpecificationVersion,
            request.SpecificationSha256,
            request.ArchitectureSha256,
            request.ExpectedRevision,
        }).Value;
}
