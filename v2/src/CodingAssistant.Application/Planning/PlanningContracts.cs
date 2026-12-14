using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Skills;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Planning;

public sealed record RecommendArchitectureRequest(
    int SchemaVersion,
    int SpecificationVersion,
    string? SpecificationSha256,
    string? Topic,
    int ExpectedRevision,
    SkillUseRequest? Skill = null);

public sealed record ProposeArchitectureRequest(
    int SchemaVersion,
    int SpecificationVersion,
    string? SpecificationSha256,
    string? Topic,
    string? RecommendedOptionId,
    string? Rationale,
    IReadOnlyList<ArchitectureOption>? Options,
    int ExpectedRevision);

public sealed record ReviewArchitectureRequest(
    int SchemaVersion,
    int ExpectedRevision,
    string? ProposalSha256,
    string? Action,
    string? SelectedOptionId,
    string? Confirmation);

public sealed record GeneratePlanRequest(
    int SchemaVersion,
    int SpecificationVersion,
    string? SpecificationSha256,
    string? ArchitectureSha256,
    int ExpectedRevision);

/// <summary>Plan approval. v1's up-front team repair authorization moves to V4 (Delegation).</summary>
public sealed record ApprovePlanRequest(int SchemaVersion, int ExpectedRevision, string? PlanSha256, string? Confirmation);

/// <summary>What the Solution Architect returns, before the domain validates it.</summary>
public sealed record ArchitectureRecommendation(string RecommendedOptionId, string Rationale,
    IReadOnlyList<ArchitectureOption> Options);

public sealed record SolutionArchitectRequest(
    ProjectId ProjectId,
    string Model,
    string Topic,
    string Objective,
    string ApprovedSpecification,
    string ReferenceId,
    string? SkillInstructions = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public OrdinaryArtifactObservation? ArtifactObservation { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CoordinationPlanningInvocation? Coordination { get; init; }
}

public sealed record TechnicalLeadRequest(
    ProjectId ProjectId,
    string Model,
    string Objective,
    string ApprovedSpecification,
    ArchitectureBinding Architecture,
    string ReferenceId)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public OrdinaryArtifactObservation? ArtifactObservation { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CoordinationPlanningInvocation? Coordination { get; init; }
}

/// <summary>The Solution Architect agent (implemented in the Agents project). Planning only; no tools.</summary>
public interface ISolutionArchitect
{
    Task<ArchitectureRecommendation> RecommendAsync(SolutionArchitectRequest request, CancellationToken cancellation);
}

/// <summary>The Technical Lead agent (implemented in the Agents project). Planning only; no tools.</summary>
public interface ITechnicalLead
{
    Task<ImplementationOutline> PlanAsync(TechnicalLeadRequest request, CancellationToken cancellation);
}

/// <summary>
/// Owner of <c>architecture_decisions</c> and <c>implementation_plans</c>. The latest specification
/// is read through the Discovery module's own query on the same transaction, so every check and
/// write sees one consistent state.
/// </summary>
public interface IPlanningStore
{
    Task<PlanningState> LoadAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>
    /// Loads the state, applies <paramref name="change"/>, and saves it with the returned activity.
    /// A concurrent change to the same revision fails with <paramref name="conflict"/>.
    /// </summary>
    Task<T> UpdateAsync<T>(ProjectId projectId, ErrorCode conflict,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation);

    Task<T> UpdateCoordinatedAsync<T>(ProjectId projectId, ErrorCode conflict, CoordinationPlanningInvocation invocation,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task<T> UpdateWithRoleKnowledgeAsync<T>(ProjectId projectId, RoleKnowledgeEvidence evidence,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task<T> UpdateWithKnowledgeAsync<T>(ProjectId projectId, KnowledgeProposalEvidence evidence,
        Func<PlanningState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);
}
