using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed partial class DelegatedRepairGrantTests
{
    [Theory]
    [InlineData("ImplementationDefect", "ConsiderScopedRepair")]
    [InlineData("NeedsVerification", "InvestigateEvidence")]
    [InlineData("SpecificationAmbiguity", "OwnerClarificationRequired")]
    [InlineData("PlanChangeRequired", "OwnerPlanDecisionRequired")]
    [InlineData("NonBlockingImprovement", "OwnerDispositionRequired")]
    public void Delegated_triage_remains_advisory_and_binds_exact_finding(string classification, string nextStep)
    {
        var (source, session, policy) = Ready(repair: false);
        var proposal = Proposal(source, session, classify: false);
        var binding = DelegatedTriageBinding.Capture(HexId.New(), session, session.Binding(), policy, source,
            proposal, "index.html", 0);
        var raw = System.Text.Json.JsonSerializer.Serialize(new
        {
            classification,
            rationale = "Grounded review evidence needs classification.",
            rootCauseHypothesis = "The output may differ from the approved requirement.",
        });
        var result = DelegatedTriageReply.Parse(binding, proposal, source, raw);
        Assert.Equal(nextStep, result.NextStep);
        Assert.False(result.SourceWriteAuthorized);
        Assert.False(result.PlanChangeAuthorized);
        Assert.False(result.Verified);
        Assert.Empty(proposal.Decisions());
        Assert.True(Sha256Hex.IsValid(binding.Digest()));
        binding.RequireCurrent(session, session.Binding(), policy, source, proposal);
    }

    [Theory]
    [InlineData("""{"classification":"ImplementationDefect","rationale":"Grounded static review.","rootCauseHypothesis":"Possible stale output.","ownerAuthorized":true}""")]
    [InlineData("""{"classification":"ImplementationDefect","classification":"PlanChangeRequired","rationale":"Grounded static review.","rootCauseHypothesis":"Possible stale output."}""")]
    [InlineData("""{"classification":"Verified","rationale":"Grounded static review.","rootCauseHypothesis":"Possible stale output."}""")]
    [InlineData("""{"classification":"ImplementationDefect","rationale":"Grounded static review."}""")]
    public void Delegated_triage_refuses_extra_authority_duplicate_fields_and_invalid_classification(string raw)
    {
        var (source, session, policy) = Ready();
        var proposal = Proposal(source, session, classify: false);
        var binding = DelegatedTriageBinding.Capture(HexId.New(), session, session.Binding(), policy, source,
            proposal, "index.html", 0);
        Assert.Throws<DomainException>(() => DelegatedTriageReply.Parse(binding, proposal, source, raw));
        Assert.Empty(proposal.Decisions());
    }

    [Fact]
    public void Delegated_triage_receipt_is_append_only_and_adaptive_readback_remains_advisory()
    {
        var (source, session, policy) = Ready();
        var proposal = Proposal(source, session, classify: false);
        var before = AdaptiveRemediationPlan.Build(session, session.Binding(), source, proposal);
        Assert.Empty(before.RepairCandidatePaths);
        var binding = DelegatedTriageBinding.Capture(HexId.New(), session, session.Binding(), policy, source,
            proposal, "index.html", 0);
        const string raw = """{"classification":"NeedsVerification","rationale":"Inspect the exact static evidence.","rootCauseHypothesis":"The apparent defect may be a false positive."}""";
        var classified = DelegatedTriageReply.Parse(binding, proposal, source, raw);
        var receipt = DelegatedTriageReceipt.Create(classified, HexId.New(), HexId.New(), "qwen2.5-coder:14b",
            Sha256Hex.Of("model").Value, Sha256Hex.Of(raw).Value);
        proposal.ClassifyDelegated(classified, receipt, Now);
        Assert.Equal(receipt, Assert.Single(proposal.Decisions()).Delegated);
        Assert.Throws<DomainException>(() => proposal.ClassifyDelegated(classified, receipt, Now));
        var plan = AdaptiveRemediationPlan.Build(session, session.Binding(), source, proposal);
        Assert.NotEqual(before.Digest(), plan.Digest());
        Assert.Equal("InvestigateEvidence", Assert.Single(plan.Actions).Kind);
        Assert.Empty(plan.RepairCandidatePaths);
        Assert.False(plan.ApprovedPlanChanged);
        Assert.False(plan.SourceWriteAuthorized);
        Assert.False(plan.Verified);
    }

    [Fact]
    public void Delegated_triage_refuses_changed_revision_and_stopped_session()
    {
        var (source, session, policy) = Ready();
        var proposal = Proposal(source, session, classify: false);
        var binding = DelegatedTriageBinding.Capture(HexId.New(), session, session.Binding(), policy, source,
            proposal, "index.html", 0);
        proposal.Classify(proposal.SnapshotSha256, 0, "index.html", 0, "NeedsVerification",
            "Owner requires further evidence.", Now);
        Assert.Throws<DomainException>(() => binding.RequireCurrent(session, session.Binding(), policy, source, proposal));
        var fresh = Proposal(source, session, classify: false);
        var current = DelegatedTriageBinding.Capture(HexId.New(), session, session.Binding(), policy, source,
            fresh, "index.html", 0);
        session.Interrupt(Now.AddSeconds(1));
        Assert.Equal(ErrorCode.StaleRevision, Assert.Throws<DomainException>(() =>
            current.RequireCurrent(session, session.Binding(), policy, source, fresh)).Error);
    }
}
