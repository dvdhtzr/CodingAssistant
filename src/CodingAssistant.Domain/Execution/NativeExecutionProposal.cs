using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum NativeEvaluationProposalState
{
    Proposed,
    Revoked,
    Interrupted,
}

/// <summary>
/// A proposal bound to one acknowledged evaluation review. Authorization always fails closed;
/// no state here represents an executable grant, reserved attempt or process launch.
/// </summary>
public sealed class NativeExecutionProposal
{
    private static readonly StateMachine<NativeEvaluationProposalState> Transitions = new([
        (NativeEvaluationProposalState.Proposed, NativeEvaluationProposalState.Revoked),
        (NativeEvaluationProposalState.Proposed, NativeEvaluationProposalState.Interrupted),
    ]);

    private NativeExecutionProposal()
    {
        Id = ReviewId = RequestId = AuthorizationSha256 = "";
        Identity = null!;
    }

    private NativeExecutionProposal(NativeEvaluationReview review, string requestId, DateTimeOffset now)
    {
        Id = HexId.New();
        ReviewId = review.Id;
        Identity = review.Identity;
        RequestId = requestId;
        CreatedUtc = UpdatedUtc = now;
        AuthorizationSha256 = ComputeAuthorization();
    }

    private string ComputeAuthorization() => CanonicalJson.Hash(new
    {
        schemaVersion = 1,
        kind = "native-evaluation-proposal-only",
        Id,
        ReviewId,
        RequestId,
        Identity,
    }).Value;

    public string Id { get; private set; }
    public string ReviewId { get; private set; }
    public string RequestId { get; private set; }
    public NativeEvaluationIdentity Identity { get; private set; }
    public string AuthorizationSha256 { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }
    public DateTimeOffset UpdatedUtc { get; private set; }
    public NativeEvaluationProposalState State { get; private set; } = NativeEvaluationProposalState.Proposed;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool Verified => false;

    public static NativeExecutionProposal Propose(NativeEvaluationReview review, NativeEvaluationIdentity? current,
        string requestId, DateTimeOffset now)
    {
        _ = HexId.Require(requestId);
        review.RequireReviewed(current);
        return new NativeExecutionProposal(review, requestId, now);
    }

    public bool Matches(NativeEvaluationReview review, NativeEvaluationIdentity? current, string requestId) =>
        review.Id == ReviewId && review.Identity == Identity && current == Identity && RequestId == requestId &&
        AuthorizationSha256 == ComputeAuthorization();

    public void RequireCurrent(NativeEvaluationReview? review, NativeEvaluationIdentity? current)
    {
        if (State != NativeEvaluationProposalState.Proposed || review is null || review.Id != ReviewId ||
            review.State != NativeEvaluationReviewState.Reviewed || review.Identity != Identity || current != Identity ||
            AuthorizationSha256 != ComputeAuthorization())
        {
            throw new DomainException(ErrorCode.EvaluationExecutionProposalNotCurrent);
        }

        review.RequireReviewed(current);
    }

    public void AuthorizeClosed(NativeEvaluationReview? review, NativeEvaluationIdentity? current, string? confirmation)
    {
        RequireCurrent(review, current);
        if (confirmation != "AUTHORIZE EVALUATION " + AuthorizationSha256)
        {
            throw new DomainException(ErrorCode.EvaluationExecutionConfirmationRequired);
        }

        var profile = RuntimeProfiles.Find("static-web");
        PilotConsentPreview.RequireClosedPolicy(profile?.QualificationStatus == "QUALIFIED", profile?.ExecutableViaRegistry == true);
    }

    public void Revoke(DateTimeOffset now)
    {
        if (State == NativeEvaluationProposalState.Proposed)
        {
            Move(NativeEvaluationProposalState.Revoked, now);
        }
    }

    public void Interrupt(DateTimeOffset now)
    {
        if (State == NativeEvaluationProposalState.Proposed)
        {
            Move(NativeEvaluationProposalState.Interrupted, now);
        }
    }

    private void Move(NativeEvaluationProposalState next, DateTimeOffset now)
    {
        State = Transitions.Move(State, next);
        UpdatedUtc = now;
    }
}
