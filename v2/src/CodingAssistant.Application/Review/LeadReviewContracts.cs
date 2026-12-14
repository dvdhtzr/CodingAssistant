using CodingAssistant.Application.Coordination;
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
    public Func<CancellationToken, Task>? RequireCurrentAsync { get; init; }
    public string? ExpectedModelDigest { get; init; }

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
