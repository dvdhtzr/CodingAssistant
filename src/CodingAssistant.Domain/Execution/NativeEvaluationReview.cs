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

    private NativeEvaluationReview()
    {
        Id = RunId = RequestId = IdentitySha256 = "";
        Identity = null!;
    }

    private NativeEvaluationReview(NativeEvaluationIdentity identity, string requestId, DateTimeOffset now)
    {
        Id = HexId.New();
        Identity = identity;
        ProjectId = new ProjectId(identity.ProjectId);
        RunId = identity.RunId;
        IdentitySha256 = CanonicalJson.Hash(identity).Value;
        RequestId = requestId;
        CreatedUtc = UpdatedUtc = now;
    }

    public string Id { get; private set; }
    public ProjectId ProjectId { get; private set; }
    public string RunId { get; private set; }
    public NativeEvaluationIdentity Identity { get; private set; }
    public string IdentitySha256 { get; private set; }
    public string RequestId { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }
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

    // The original identity remains unchanged. The distinct versioned generation
    // occupies a different unique hash, and infrastructure requires its durable
    // successor receipt before every transition. No executable authority here.
    public static NativeEvaluationReview StageSuccessor(NativeEvaluationIdentity current, string generation, DateTimeOffset now)
    {
        var review = Stage(current, generation, now);
        if (!Sha256Hex.IsValid(current.CoverageAuthoritySha256))
        {
            throw new DomainException(ErrorCode.BehavioralContractReviewRequired);
        }

        review.IdentitySha256 = SuccessorIdentityHash(current, generation);
        return review;
    }

    public static string SuccessorIdentityHash(NativeEvaluationIdentity identity, string generation) =>
        CanonicalJson.Hash(new
        {
            Version = "native-evaluation-successor-review-v1",
            Identity = identity,
            Generation = HexId.Require(generation),
        }).Value;

    public bool IsSuccessor() => IdentitySha256 == SuccessorIdentityHash(Identity, RequestId);

    public string ReviewConfirmation() => IsSuccessor()
        ? "REVIEW SUCCESSOR EVALUATION " + IdentitySha256
        : "REVIEW EVALUATION " + Identity.ReviewSha256;

    public bool Matches(NativeEvaluationIdentity? current, string requestId) =>
        Identity == current && RequestId == requestId && StoredIdentityMatches();

    public void Acknowledge(NativeEvaluationIdentity? current, string? confirmation, DateTimeOffset now)
    {
        if (State != NativeEvaluationReviewState.Previewed)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        RequireCurrent(current);
        if (confirmation != ReviewConfirmation())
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
        if (current is null || current != Identity || !StoredIdentityMatches())
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        current.RequireValid();
    }

    private bool StoredIdentityMatches() =>
        Identity is not null && Identity.ProjectId == ProjectId.Value && Identity.RunId == RunId &&
        (IdentitySha256 == CanonicalJson.Hash(Identity).Value || IsSuccessor());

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
