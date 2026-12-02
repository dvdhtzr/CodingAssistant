using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum NativeEvaluationReviewState
{
    Previewed,
    Reviewed,
    Cancelled,
    Interrupted,
}

/// <summary>Planning acknowledgement only. No executable authority or runtime qualification.</summary>
public sealed class NativeEvaluationReview
{
    private static readonly StateMachine<NativeEvaluationReviewState> Transitions = new([
        (NativeEvaluationReviewState.Previewed, NativeEvaluationReviewState.Reviewed),
        (NativeEvaluationReviewState.Previewed, NativeEvaluationReviewState.Cancelled),
        (NativeEvaluationReviewState.Reviewed, NativeEvaluationReviewState.Cancelled),
        (NativeEvaluationReviewState.Previewed, NativeEvaluationReviewState.Interrupted),
    ]);

    private NativeEvaluationReview(NativeEvaluationIdentity identity, string requestId, DateTimeOffset now)
    {
        Id = HexId.New();
        Identity = identity;
        RequestId = requestId;
        CreatedUtc = UpdatedUtc = now;
    }

    public string Id { get; }
    public NativeEvaluationIdentity Identity { get; }
    public string RequestId { get; }
    public DateTimeOffset CreatedUtc { get; }
    public DateTimeOffset UpdatedUtc { get; private set; }
    public NativeEvaluationReviewState State { get; private set; } = NativeEvaluationReviewState.Previewed;

    public static NativeEvaluationReview Stage(NativeEvaluationIdentity? current, string requestId, DateTimeOffset now)
    {
        _ = HexId.Require(requestId);
        if (current is null)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        current.RequireValid();
        return new NativeEvaluationReview(current, requestId, now);
    }

    public bool Matches(NativeEvaluationIdentity? current, string requestId) =>
        Identity == current && RequestId == requestId;

    public void Acknowledge(NativeEvaluationIdentity? current, string? confirmation, DateTimeOffset now)
    {
        if (State != NativeEvaluationReviewState.Previewed)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        RequireCurrent(current);
        if (confirmation != "REVIEW EVALUATION " + Identity.ReviewSha256)
        {
            throw new DomainException(ErrorCode.EvaluationPlanConfirmationRequired);
        }

        Move(NativeEvaluationReviewState.Reviewed, now);
    }

    public void RequireReviewed(NativeEvaluationIdentity? current)
    {
        if (State != NativeEvaluationReviewState.Reviewed)
        {
            throw new DomainException(ErrorCode.EvaluationPlanReviewRequired);
        }

        RequireCurrent(current);
    }

    private void RequireCurrent(NativeEvaluationIdentity? current)
    {
        if (current is null || current != Identity)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        current.RequireValid();
    }

    public void Cancel(DateTimeOffset now)
    {
        if (State is NativeEvaluationReviewState.Previewed or NativeEvaluationReviewState.Reviewed)
        {
            Move(NativeEvaluationReviewState.Cancelled, now);
        }
    }

    public void Interrupt(DateTimeOffset now)
    {
        if (State == NativeEvaluationReviewState.Previewed)
        {
            Move(NativeEvaluationReviewState.Interrupted, now);
        }
    }

    private void Move(NativeEvaluationReviewState next, DateTimeOffset now)
    {
        State = Transitions.Move(State, next);
        UpdatedUtc = now;
    }
}
