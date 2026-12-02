using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task Native_evaluation_identity_is_captured_from_validated_current_evidence()
    {
        var input = await EvaluationInputAsync();
        var contract = Contract(input);
        var receipt = Reviewed(input, contract);
        var preview = Preview(input, contract);
        var binding = Bind(input, receipt, preview);
        var identity = binding.Identity;
        Assert.Equal(input.Scope.TaskId, identity.ProjectId);
        Assert.Equal(input.Scope.EngineeringRunId, identity.RunId);
        Assert.Equal(receipt.Id, identity.BehavioralReviewId);
        Assert.Equal(input.Scope.PlanSha256, identity.PlanSha256);
        Assert.Equal(input.Scope.SpecificationSha256, identity.SpecificationSha256);
        Assert.Equal(input.Scope.ArchitectureSha256, identity.ArchitectureSha256);
        Assert.Equal(input.Scope.Model, identity.Model);
        Assert.Equal(input.Archive.SourceFingerprint, identity.SourceFingerprint);
        Assert.Equal(input.Archive.ScopeSha256, identity.ScopeSha256);
        Assert.Equal(input.Archive.LineageSha256, identity.LineageSha256);
        Assert.Equal(input.Archive.ArchiveSha256, identity.ArchiveSha256);
        Assert.Equal(input.Archive.BindingSha256, identity.ArchiveBindingSha256);
        Assert.Equal(input.CriteriaSha256, identity.CriteriaSha256);
        Assert.Equal(input.BindingSha256, identity.InputSha256);
        Assert.Equal(binding.BindingSha256, identity.ReviewSha256);
        Assert.Equal(binding.AdmissionSha256, identity.AdmissionSha256);
        Assert.Equal(preview["candidateSha256"]!.GetValue<string>(), identity.CandidateSha256);
        Assert.Equal(receipt.ContractSha256, identity.ContractSha256);
        Assert.Equal(receipt.EvaluatorSha256, identity.EvaluatorSha256);
        Assert.Equal(NativeEvaluationIdentity.CurrentProfileSha256(), identity.ProfileSha256);
        Assert.Equal(identity, Bind(input, receipt, preview).Identity);
    }

    [Fact]
    public async Task Native_evaluation_review_cannot_be_reused_with_another_behavioral_receipt()
    {
        var input = await EvaluationInputAsync();
        var contract = Contract(input);
        var receipt = Reviewed(input, contract);
        var preview = Preview(input, contract);
        var binding = Bind(input, receipt, preview);
        var identity = binding.Identity;
        var now = DateTimeOffset.UnixEpoch;
        var review = NativeEvaluationReview.Stage(identity, new string('b', 32), now);
        var changed = Bind(input, receipt with { Id = new string('c', 32) }, preview).Identity;
        Assert.Equal(identity.ArchiveSha256, changed.ArchiveSha256);
        Assert.Equal(identity.AdmissionSha256, changed.AdmissionSha256);
        Assert.NotEqual(identity.ReviewSha256, changed.ReviewSha256);
        Assert.Throws<DomainException>(() => review.Acknowledge(changed, "REVIEW EVALUATION " + identity.ReviewSha256, now));
        review.Acknowledge(identity, "REVIEW EVALUATION " + identity.ReviewSha256, now);
        Assert.Throws<DomainException>(() => NativeExecutionProposal.Propose(review, changed, new string('d', 32), now));
        Assert.Throws<DomainException>(() => Bind(input, receipt with { State = "Revoked" }, preview));
    }
}
