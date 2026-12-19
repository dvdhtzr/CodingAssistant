using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class DelegatedReviewDispatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static (CollaborationSession Session, DelegationState Policy, CommunicationReceipt Receipt) Fixture(
        AgentRole target, string kind = "ReviewRequested", string[]? operations = null)
    {
        var planning = PlanningScenario.WithApprovedPlan(Now);
        var run = EngineeringRunState.Admit(planning, PlanningScenario.Model, Now);
        var delegation = new DelegationState(planning, []);
        var policy = delegation.Propose(0, run.Run.PlanSha256,
            operations ?? ["SendMessage", "ScheduleWork", "ReviewCode", "ReviewAcceptance"], Now);
        delegation.Approve(policy.Revision, policy.PolicySha256, "APPROVE " + policy.PolicySha256, Now);
        // Synthetic binding for the domain gate only. Host persistence must independently prove actual source lineage.
        var binding = new CollaborationBinding(run.Run.ProjectId, run.Run.Id, run.Run.PlanSha256, run.SourceFingerprint(),
            Sha256Hex.Of("fixture lineage").Value, policy.Revision, policy.PolicySha256);
        var session = CollaborationSession.Admit(HexId.New(), binding, binding.Digest(), "START " + binding.Digest(), Now);
        var scope = new CommunicationContext(binding.ProjectId, binding.RunId, "notes-page", 1, AgentRole.TechnicalLead,
            binding.PlanSha256, binding.SourceSha256, binding.PolicyRevision, binding.PolicySha256, HexId.New());
        var proposal = AgentCommunication.Validate(scope, new CommunicationDraft(AgentRole.ProductOwner.ToString(), kind, "Inspect the assigned source.",
            RequestedRole: kind == "ReviewRequested" ? target.ToString() :
                kind == "RepairRequested" ? AgentRole.SoftwareEngineer.ToString() : null));
        return (session, delegation, new CommunicationReceipt(1, proposal, 0, session.Id, session.Revision, HexId.New(), Now));
    }

    [Fact]
    public void Manual_review_binding_preserves_the_previous_digest()
    {
        var hash = Sha256Hex.Of("fixture").Value;
        var binding = new LeadReviewBinding(HexId.New(), hash, hash, hash, hash, hash, PlanningScenario.Model, hash);
        var legacy = new
        {
            binding.RunId,
            binding.PlanSha256,
            binding.SpecificationSha256,
            binding.ArchitectureSha256,
            binding.SourceSha256,
            binding.LineageSha256,
            binding.Model,
            binding.ModelDigest,
        };
        Assert.Equal(CanonicalJson.Hash(legacy).Value, binding.Digest());
        Assert.Equal(CanonicalJson.Hash(new { role = "QaEngineer", binding = legacy }).Value, binding.Digest(AgentRole.QaEngineer));
    }

    [Theory]
    [InlineData(AgentRole.LeadSoftwareEngineer)]
    [InlineData(AgentRole.QaEngineer)]
    public void Exact_review_request_binds_only_its_independent_recipient(AgentRole target)
    {
        var (session, policy, receipt) = Fixture(target);
        var origin = DelegatedReviewDispatch.Capture(session, session.Binding(), policy, HexId.New(), receipt);

        Assert.Equal(target, origin.Reviewer);
        Assert.Equal(receipt.Sequence, origin.MessageSequence);
        Assert.Equal(receipt.LeaseId, origin.LeaseId);
        Assert.Equal(session.Binding(), origin.Source);
        Assert.True(Sha256Hex.IsValid(origin.Digest()));
        DelegatedReviewDispatch.RequireCurrent(origin, session, session.Binding(), policy, receipt);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, Assert.Throws<DomainException>(() =>
            policy.Authorize(AgentRole.TechnicalLead, DelegatedOperation.RequestRepair,
                origin.Source.PolicyRevision, origin.Source.PolicySha256)).Error);
    }

    [Theory]
    [InlineData(AgentRole.SoftwareEngineer, "ReviewRequested")]
    [InlineData(AgentRole.LeadSoftwareEngineer, "Recommendation")]
    [InlineData(AgentRole.QaEngineer, "RepairRequested")]
    [InlineData(AgentRole.ProductOwner, "CompletionRequested")]
    public void Other_messages_never_dispatch_a_review(AgentRole target, string kind)
    {
        var (session, policy, receipt) = Fixture(target, kind);
        Assert.Null(DelegatedReviewDispatch.Target(receipt.Proposal));
        Assert.Equal(ErrorCode.InvalidInput, Assert.Throws<DomainException>(() =>
            DelegatedReviewDispatch.Capture(session, session.Binding(), policy, HexId.New(), receipt)).Error);
    }

    [Fact]
    public void Review_requires_its_own_delegation_operation()
    {
        var (session, policy, receipt) = Fixture(AgentRole.QaEngineer, operations: ["SendMessage", "ScheduleWork", "ReviewCode"]);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, Assert.Throws<DomainException>(() =>
            DelegatedReviewDispatch.Capture(session, session.Binding(), policy, HexId.New(), receipt)).Error);
    }

    [Fact]
    public void Changed_receipt_or_source_and_interrupted_epoch_are_refused()
    {
        var (session, policy, receipt) = Fixture(AgentRole.LeadSoftwareEngineer);
        var origin = DelegatedReviewDispatch.Capture(session, session.Binding(), policy, HexId.New(), receipt);
        var changed = receipt with { LeaseId = HexId.New() };
        Assert.Equal(ErrorCode.SourceChanged, Assert.Throws<DomainException>(() =>
            DelegatedReviewDispatch.RequireCurrent(origin, session, session.Binding(), policy, changed)).Error);
        var changedSource = session.Binding() with { SourceSha256 = Sha256Hex.Of("different source").Value };
        Assert.Equal(ErrorCode.SourceChanged, Assert.Throws<DomainException>(() =>
            DelegatedReviewDispatch.RequireCurrent(origin, session, changedSource, policy, receipt)).Error);
        session.Interrupt(Now.AddSeconds(1));
        Assert.Equal(ErrorCode.StaleRevision, Assert.Throws<DomainException>(() =>
            DelegatedReviewDispatch.RequireCurrent(origin, session, session.Binding(), policy, receipt)).Error);
    }

    [Fact]
    public void Revocation_prevents_review_even_with_a_previously_accepted_message()
    {
        var (session, policy, receipt) = Fixture(AgentRole.QaEngineer);
        var origin = DelegatedReviewDispatch.Capture(session, session.Binding(), policy, HexId.New(), receipt);
        policy.Revoke(origin.Source.PolicyRevision, origin.Source.PolicySha256, "REVOKE " + origin.Source.PolicySha256);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, Assert.Throws<DomainException>(() =>
            DelegatedReviewDispatch.RequireCurrent(origin, session, session.Binding(), policy, receipt)).Error);
    }
}
