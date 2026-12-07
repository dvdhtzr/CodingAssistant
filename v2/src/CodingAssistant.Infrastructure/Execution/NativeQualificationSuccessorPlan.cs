using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

// Immutable, metadata-only binding. Generation is deterministic per original review,
// so even a different request cannot create another successor for the same candidate.
internal sealed record NativeQualificationSuccessorBinding(string Version, string ProjectId, string IdentitySha256,
    string PredecessorReviewId, string PredecessorProposalId, string PredecessorAdmissionId, string PredecessorAttemptId,
    string PredecessorAuthorizationSha256, string PredecessorConsentSha256, string PredecessorDescriptorSha256,
    string PredecessorTransportSha256, string HistoricalBindingSha256, string HistoricalEvidenceSha256,
    string EngineId, string Generation);

internal sealed record NativeQualificationSuccessorPlan(NativeQualificationSuccessorBinding Binding)
{
    internal const string CurrentVersion = "native-qualification-prelaunch-successor-v1";

    public string PlanSha256 => CanonicalJson.Hash(Binding).Value;
    public string Confirmation => "APPROVE QUALIFICATION SUCCESSOR " + CurrentVersion + " " + PlanSha256;
    public bool ExecutionEnabled => false;

    internal string ReviewConfirmation(NativeEvaluationIdentity identity) =>
        "REVIEW SUCCESSOR EVALUATION " + NativeEvaluationReview.SuccessorIdentityHash(identity, Binding.Generation);

    internal static string GenerationFor(NativeEvaluationIdentity identity, string predecessorReviewId) =>
        CanonicalJson.Hash(new
        {
            Version = CurrentVersion,
            Identity = identity,
            PredecessorReviewId = HexId.Require(predecessorReviewId),
        }).Value[..HexId.Length];
}
