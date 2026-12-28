using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Application.Knowledge;

/// <summary>Durable readback for completed model-free retrieval evaluations.</summary>
public interface IKnowledgeEvaluationStore
{
    Task<KnowledgeEvaluationReport> SaveAsync(KnowledgeEvaluationReport report, CancellationToken cancellation);
    Task<KnowledgeEvaluationReport?> FindAsync(string reportId, CancellationToken cancellation);
}

/// <summary>Host-observed retrieval hits for one frozen evaluation case. It contains no model output.</summary>
public sealed record KnowledgeEvaluationObservation(string CaseId, IReadOnlyList<KnowledgeEvaluationHit> Hits);

public sealed record KnowledgeEvaluationPairPlanSnapshot(KnowledgeEvaluationPairPlan Plan, string State,
    DateTimeOffset? ApprovedUtc)
{
    public string PlanSha256 => Plan.Digest();
    public string Confirmation => Plan.Confirmation();
}

public interface IKnowledgeEvaluationPairPlanStore
{
    Task<KnowledgeEvaluationPairPlanSnapshot> SaveDraftAsync(KnowledgeEvaluationPairPlan plan,
        CancellationToken cancellation);
    Task<KnowledgeEvaluationPairPlanSnapshot> ApproveAsync(string planId, string? confirmation,
        DateTimeOffset approvedUtc, CancellationToken cancellation);
    Task<KnowledgeEvaluationPairPlanSnapshot?> FindAsync(string planId, CancellationToken cancellation);
}
