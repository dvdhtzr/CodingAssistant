using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class NativeEvaluationLedgerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    private static string Hash(string value) => Sha256Hex.Of(value).Value;

    private static string Id(int value) => value.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);

    private static NativeEvaluationIdentity Identity() => new(
        Id(1), Id(2), Id(3), Hash("plan"), Hash("specification"), Hash("architecture"), "fixture-model",
        Hash("source"), Hash("scope"), Hash("lineage"), Hash("archive"), Hash("archive binding"),
        Hash("criteria"), Hash("input"), Hash("review"), Hash("admission"), Hash("candidate"),
        Hash("contract"), Hash("evaluator"), NativeEvaluationIdentity.CurrentProfileSha256());

    private static NativeEvaluationReview Reviewed(NativeEvaluationIdentity identity)
    {
        var review = NativeEvaluationReview.Stage(identity, Id(4), Now);
        review.Acknowledge(identity, "REVIEW EVALUATION " + identity.ReviewSha256, Now);
        return review;
    }

    [Fact]
    public void Planning_acknowledgement_is_not_execution_authority()
    {
        var identity = Identity();
        var review = NativeEvaluationReview.Stage(identity, Id(4), Now);
        Assert.Equal(NativeEvaluationReviewState.Previewed, review.State);
        Assert.Throws<DomainException>(() => NativeExecutionProposal.Propose(review, identity, Id(5), Now));
        Assert.Throws<DomainException>(() => review.Acknowledge(identity, "REVIEW EVALUATION " + identity.AdmissionSha256, Now));
        Assert.Equal(NativeEvaluationReviewState.Previewed, review.State);
        review.Acknowledge(identity, "REVIEW EVALUATION " + identity.ReviewSha256, Now);
        var proposal = NativeExecutionProposal.Propose(review, identity, Id(5), Now);
        Assert.Equal(NativeEvaluationProposalState.Proposed, proposal.State);
        Assert.False(proposal.ExecutionEnabled);
        Assert.False(proposal.RuntimeQualified);
        Assert.False(proposal.Verified);
        Assert.Equal(ErrorCode.EvaluationExecutionConfirmationRequired, Assert.Throws<DomainException>(() =>
            proposal.AuthorizeClosed(review, identity, "AUTHORIZE EVALUATION " + identity.AdmissionSha256)).Error);
        Assert.Equal(ErrorCode.EvaluationRuntimeUnqualified, Assert.Throws<DomainException>(() =>
            proposal.AuthorizeClosed(review, identity, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256)).Error);
        Assert.Equal(NativeEvaluationProposalState.Proposed, proposal.State);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("run")]
    [InlineData("behavioral-review")]
    [InlineData("plan")]
    [InlineData("specification")]
    [InlineData("architecture")]
    [InlineData("model")]
    [InlineData("source")]
    [InlineData("scope")]
    [InlineData("lineage")]
    [InlineData("archive")]
    [InlineData("archive-binding")]
    [InlineData("criteria")]
    [InlineData("input")]
    [InlineData("review")]
    [InlineData("admission")]
    [InlineData("candidate")]
    [InlineData("contract")]
    [InlineData("evaluator")]
    [InlineData("profile")]
    public void Every_changed_current_binding_denies_review_and_proposal_authorization(string field)
    {
        var identity = Identity();
        var changed = Change(identity, field);
        var review = NativeEvaluationReview.Stage(identity, Id(4), Now);
        Assert.Equal(ErrorCode.SourceScopeChanged, Assert.Throws<DomainException>(() =>
            review.Acknowledge(changed, "REVIEW EVALUATION " + identity.ReviewSha256, Now)).Error);
        Assert.Equal(NativeEvaluationReviewState.Previewed, review.State);
        review.Acknowledge(identity, "REVIEW EVALUATION " + identity.ReviewSha256, Now);
        Assert.Equal(ErrorCode.SourceScopeChanged, Assert.Throws<DomainException>(() =>
            NativeExecutionProposal.Propose(review, changed, Id(5), Now)).Error);
        var proposal = NativeExecutionProposal.Propose(review, identity, Id(5), Now);
        Assert.Equal(ErrorCode.EvaluationExecutionProposalNotCurrent, Assert.Throws<DomainException>(() =>
            proposal.AuthorizeClosed(review, changed, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256)).Error);
        Assert.False(proposal.Matches(review, changed, Id(5)));
        Assert.Equal(NativeEvaluationProposalState.Proposed, proposal.State);
    }

    [Fact]
    public void Missing_and_invalid_evidence_cannot_stage_or_advance()
    {
        var identity = Identity();
        Assert.Throws<DomainException>(() => NativeEvaluationReview.Stage(null, Id(4), Now));
        Assert.Throws<DomainException>(() => NativeEvaluationReview.Stage(identity with { LineageSha256 = "" }, Id(4), Now));
        Assert.Throws<DomainException>(() => NativeEvaluationReview.Stage(identity with { ProfileSha256 = Hash("forged profile") }, Id(4), Now));
        Assert.Throws<DomainException>(() => NativeEvaluationReview.Stage(identity, "bad-id", Now));
        var review = NativeEvaluationReview.Stage(identity, Id(4), Now);
        Assert.Throws<DomainException>(() => review.Acknowledge(null, "REVIEW EVALUATION " + identity.ReviewSha256, Now));
        review.Acknowledge(identity, "REVIEW EVALUATION " + identity.ReviewSha256, Now);
        Assert.Throws<DomainException>(() => NativeExecutionProposal.Propose(review, null, Id(5), Now));
        Assert.Throws<DomainException>(() => NativeExecutionProposal.Propose(review, identity, "bad-id", Now));
        var proposal = NativeExecutionProposal.Propose(review, identity, Id(5), Now);
        Assert.Equal(ErrorCode.EvaluationExecutionProposalNotCurrent, Assert.Throws<DomainException>(() =>
            proposal.AuthorizeClosed(review, null, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256)).Error);
    }

    [Fact]
    public void Request_matching_is_exact_and_other_reviews_and_proposals_cannot_share_authorization()
    {
        var identity = Identity();
        var review = Reviewed(identity);
        Assert.True(review.Matches(identity, Id(4)));
        Assert.False(review.Matches(identity, Id(6)));
        Assert.False(review.Matches(identity with { LineageSha256 = Hash("changed") }, Id(4)));
        var proposal = NativeExecutionProposal.Propose(review, identity, Id(5), Now);
        Assert.True(proposal.Matches(review, identity, Id(5)));
        Assert.False(proposal.Matches(review, identity, Id(6)));
        var other = Reviewed(identity);
        Assert.False(proposal.Matches(other, identity, Id(5)));
        Assert.Equal(ErrorCode.EvaluationExecutionProposalNotCurrent, Assert.Throws<DomainException>(() =>
            proposal.AuthorizeClosed(other, identity, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256)).Error);
        var second = NativeExecutionProposal.Propose(other, identity, Id(6), Now);
        Assert.NotEqual(proposal.AuthorizationSha256, second.AuthorizationSha256);
        Assert.Equal(ErrorCode.EvaluationExecutionConfirmationRequired, Assert.Throws<DomainException>(() =>
            second.AuthorizeClosed(other, identity, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256)).Error);
    }

    [Fact]
    public void Cancellation_and_revocation_are_terminal_and_never_imply_cleanup_or_authorization()
    {
        var identity = Identity();
        var review = Reviewed(identity);
        var proposal = NativeExecutionProposal.Propose(review, identity, Id(5), Now);
        review.Cancel(Now);
        review.Cancel(Now);
        Assert.Equal(NativeEvaluationReviewState.Cancelled, review.State);
        Assert.Throws<DomainException>(() => review.Acknowledge(identity, "REVIEW EVALUATION " + identity.ReviewSha256, Now));
        Assert.Equal(ErrorCode.EvaluationExecutionProposalNotCurrent, Assert.Throws<DomainException>(() =>
            proposal.AuthorizeClosed(review, identity, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256)).Error);
        Assert.Throws<DomainException>(() => NativeExecutionProposal.Propose(review, identity, Id(6), Now));
        var another = Reviewed(identity);
        var revoked = NativeExecutionProposal.Propose(another, identity, Id(7), Now);
        revoked.Revoke(Now);
        revoked.Interrupt(Now);
        Assert.Equal(NativeEvaluationProposalState.Revoked, revoked.State);
        Assert.Equal(ErrorCode.EvaluationExecutionProposalNotCurrent, Assert.Throws<DomainException>(() =>
            revoked.AuthorizeClosed(another, identity, "AUTHORIZE EVALUATION " + revoked.AuthorizationSha256)).Error);
    }

    [Fact]
    public void Restart_interrupts_unfinished_review_and_proposal_without_replay()
    {
        var identity = Identity();
        var pending = NativeEvaluationReview.Stage(identity, Id(4), Now);
        pending.Interrupt(Now);
        pending.Cancel(Now);
        Assert.Equal(NativeEvaluationReviewState.Interrupted, pending.State);
        Assert.Throws<DomainException>(() => pending.Acknowledge(identity, "REVIEW EVALUATION " + identity.ReviewSha256, Now));
        var review = Reviewed(identity);
        review.Interrupt(Now);
        Assert.Equal(NativeEvaluationReviewState.Reviewed, review.State);
        var proposal = NativeExecutionProposal.Propose(review, identity, Id(5), Now);
        proposal.Interrupt(Now);
        proposal.Interrupt(Now);
        proposal.Revoke(Now);
        Assert.Equal(NativeEvaluationProposalState.Interrupted, proposal.State);
        Assert.Equal(ErrorCode.EvaluationExecutionProposalNotCurrent, Assert.Throws<DomainException>(() =>
            proposal.AuthorizeClosed(review, identity, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256)).Error);
    }

    [Fact]
    public void Successor_review_has_distinct_generation_and_requires_new_review_confirmation()
    {
        var identity = Identity() with { CoverageAuthoritySha256 = Hash("sealed coverage") };
        var original = Reviewed(identity);
        var successor = NativeEvaluationReview.StageSuccessor(identity, Id(8), Now);
        Assert.Equal(identity, successor.Identity);
        Assert.NotEqual(original.IdentitySha256, successor.IdentitySha256);
        Assert.True(successor.IsSuccessor());
        Assert.False(original.IsSuccessor());
        Assert.Throws<DomainException>(() => successor.Acknowledge(identity, original.ReviewConfirmation(), Now));
        successor.Acknowledge(identity, successor.ReviewConfirmation(), Now);
        var proposal = NativeExecutionProposal.Propose(successor, identity, Id(9), Now);
        Assert.False(proposal.ExecutionEnabled);
        Assert.Throws<DomainException>(() => NativeEvaluationReview.StageSuccessor(Identity(), Id(8), Now));
        Assert.NotEqual(successor.IdentitySha256, NativeEvaluationReview.SuccessorIdentityHash(identity, Id(10)));
        Assert.Throws<DomainException>(() => NativeExecutionProposal.Propose(successor, identity with { SourceFingerprint = Hash("changed") }, Id(11), Now));
    }

    private static NativeEvaluationIdentity Change(NativeEvaluationIdentity identity, string field) => field switch
    {
        "project" => identity with { ProjectId = Id(10) },
        "run" => identity with { RunId = Id(10) },
        "behavioral-review" => identity with { BehavioralReviewId = Id(10) },
        "plan" => identity with { PlanSha256 = Hash("changed") },
        "specification" => identity with { SpecificationSha256 = Hash("changed") },
        "architecture" => identity with { ArchitectureSha256 = Hash("changed") },
        "model" => identity with { Model = "different-model" },
        "source" => identity with { SourceFingerprint = Hash("changed") },
        "scope" => identity with { ScopeSha256 = Hash("changed") },
        "lineage" => identity with { LineageSha256 = Hash("changed") },
        "archive" => identity with { ArchiveSha256 = Hash("changed") },
        "archive-binding" => identity with { ArchiveBindingSha256 = Hash("changed") },
        "criteria" => identity with { CriteriaSha256 = Hash("changed") },
        "input" => identity with { InputSha256 = Hash("changed") },
        "review" => identity with { ReviewSha256 = Hash("changed") },
        "admission" => identity with { AdmissionSha256 = Hash("changed") },
        "candidate" => identity with { CandidateSha256 = Hash("changed") },
        "contract" => identity with { ContractSha256 = Hash("changed") },
        "evaluator" => identity with { EvaluatorSha256 = Hash("changed") },
        "profile" => identity with { ProfileSha256 = Hash("changed") },
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };
}
