using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

public sealed record RunRepairAttempt(string JobId, string ParentRunId, string ChildRunId, string ProposalId,
    string BindingSha256, string ParentSourceSha256, string? ChildLineageSha256, string State, string Strategy,
    IReadOnlyList<string> Paths);

/// <summary>Exact ancestral attempts through the requested saved run. Never an admission decision.</summary>
public sealed record RunRepairProgress(string ProjectId, string RunId, string SourceSha256, string? LineageSha256,
    bool CurrentSource, IReadOnlyList<RunRepairAttempt> Attempts, RepairRecoveryHistory? AdvisoryRecovery,
    string? AuthorizationId, LineageConvergenceDecision? Convergence, string? Refusal)
{
    public bool SourceWriteAuthorized => false;
    public bool Verified => false;
    public bool ExecutionEnabled => false;
}

/// <summary>Internal snapshot for composing an Atlas overlay from the same saved source revision.</summary>
public sealed record RunReviewEvidence(VerificationSource Source, EngineeringIssuePage Issues, RunRepairProgress RepairProgress);

public interface IRunReviewEvidenceReader
{
    Task<RunReviewEvidence> ReadAsync(ProjectId project, string runId, CancellationToken cancellation);
}
