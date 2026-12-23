using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>Host-selected file and exact approved planning/source snapshot. Not an HTTP request.</summary>
public sealed record LeadReviewRequest(ProjectId ProjectId, string Model, string ReferenceId, string Objective,
    string ApprovedSpecification, ImplementationPlan Plan, ArchitectureBinding Architecture, string SourceSha256,
    EngineeringSourceFile File, IReadOnlyList<EngineeringSourceFile> Files,
    Func<int, string, Task> OnRejected)
{
    /// <summary>Told how many optional quotes of an accepted QA answer were left out as unproven.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<int, Task>? OnEvidenceLeftOut { get; init; }

    public Func<CancellationToken, Task>? RequireCurrentAsync { get; init; }
    public string? ExpectedModelDigest { get; init; }

    /// <summary>What the host saw when this exact version was tested in Docker, for QA only.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? WebTestResults { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public RoleKnowledgeInvocation? Knowledge { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CoordinationLeadInvocation? Coordination { get; init; }
}

public sealed record LeadReviewResult(LeadFileAssessment Assessment, string ResponseSha256);

public interface ILeadSourceReviewer
{
    Task<LeadReviewResult> ReviewAsync(LeadReviewRequest request, CancellationToken cancellation);
}
