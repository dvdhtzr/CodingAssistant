using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class DelegationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Routine = ["WriteSource", "ScheduleWork", "SendMessage"];

    private static ErrorCode ErrorOf(Action action) => Assert.Throws<DomainException>(action).Error;

    private static DelegationState Ready() => new(PlanningScenario.WithApprovedPlan(Now), []);

    private static DelegationPolicy Approved(DelegationState state)
    {
        var policy = state.Propose(0, state.Planning.LatestPlan!.PlanSha256, Routine, Now);
        return state.Approve(policy.Revision, policy.PolicySha256, "APPROVE " + policy.PolicySha256, Now);
    }

    public static TheoryData<string[]> InvalidOperations => new()
    {
        Array.Empty<string>(),
        new[] { "WriteSource", "WriteSource" },
        new[] { "Deploy" },
        new[] { "writesource" },
        new[] { "2" },
        new[] { "SendMessage", "ScheduleWork", "WriteSource", "ReviewCode", "ReviewAcceptance", "RequestRepair", "Execute" },
    };

    [Theory]
    [MemberData(nameof(InvalidOperations))]
    public void Only_the_routine_operations_can_be_delegated(string[] operations)
    {
        var state = Ready();

        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() => state.Propose(0, state.Planning.LatestPlan!.PlanSha256, operations, Now)));
    }

    [Fact]
    public void Proposal_binds_the_current_approved_plan_and_revision()
    {
        var state = Ready();
        var plan = state.Planning.LatestPlan!;
        var unplanned = new DelegationState(new PlanningState(ProjectId.New(), null, [], []), []);

        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() => unplanned.Propose(0, plan.PlanSha256, Routine, Now)));
        Assert.Equal(ErrorCode.StaleImplementationPlan, ErrorOf(() => state.Propose(0, Sha256Hex.Of("x").Value, Routine, Now)));
        Assert.Equal(ErrorCode.StaleDelegationPolicy, ErrorOf(() => state.Propose(1, plan.PlanSha256, Routine, Now)));

        var policy = state.Propose(0, plan.PlanSha256, Routine, Now);

        Assert.Equal((1, DelegationStatus.Proposed, plan.PlanSha256), (policy.Revision, policy.Status, policy.PlanSha256));
        Assert.Equal([DelegatedOperation.ScheduleWork, DelegatedOperation.SendMessage, DelegatedOperation.WriteSource],
            policy.Operations);
        Assert.True(state.IsCurrent(policy));
    }

    [Fact]
    public void A_new_proposal_supersedes_the_previous_revision()
    {
        var state = Ready();
        var first = Approved(state);

        var second = state.Propose(1, first.PlanSha256, ["SendMessage"], Now);

        Assert.Equal((DelegationStatus.Superseded, 2), (first.Status, second.Revision));
        Assert.False(state.IsCurrent(first));
        Assert.Equal("Superseded", state.EffectiveStatus(first));
    }

    [Fact]
    public void Approval_needs_the_exact_revision_hash_and_phrase()
    {
        var state = Ready();
        var policy = state.Propose(0, state.Planning.LatestPlan!.PlanSha256, Routine, Now);
        var hash = policy.PolicySha256;

        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => state.Approve(1, hash, "REVOKE " + hash, Now)));
        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => state.Approve(2, hash, "APPROVE " + hash, Now)));
        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => state.Approve(1, Sha256Hex.Of("x").Value, "APPROVE " + hash, Now)));

        state.Approve(1, hash, "APPROVE " + hash, Now);

        Assert.Equal((DelegationStatus.Approved, Now), (policy.Status, policy.ApprovedUtc));
        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => state.Approve(1, hash, "APPROVE " + hash, Now)));
    }

    [Fact]
    public void A_policy_for_an_outdated_plan_is_stale_and_cannot_be_approved()
    {
        var planning = PlanningScenario.WithApprovedPlan(Now);
        var state = new DelegationState(planning, []);
        var policy = state.Propose(0, planning.LatestPlan!.PlanSha256, Routine, Now);

        // The Technical Lead's plan is regenerated and approved again.
        var spec = planning.Specification!;
        var next = planning.ProposePlan(1, spec.Version, spec.Sha256, planning.Architecture.Sha256, PlanningScenario.Model,
            PlanningScenario.Outline with { Summary = "A different but still valid plan summary." }, Now);
        planning.ApprovePlan(2, next.PlanSha256, "APPROVE " + next.PlanSha256, Now);

        Assert.Equal("STALE_APPROVALS", state.EffectiveStatus(policy));
        Assert.Equal(ErrorCode.StaleDelegationPolicy, ErrorOf(() =>
            state.Approve(1, policy.PolicySha256, "APPROVE " + policy.PolicySha256, Now)));
    }

    [Fact]
    public void Revocation_needs_the_exact_phrase_but_never_a_current_plan()
    {
        var state = Ready();
        var policy = Approved(state);
        var hash = policy.PolicySha256;

        // Reopening a decision invalidates the plan; the owner can still revoke.
        state.Planning.ProposeDecision(PlanningScenario.Proposal(state.Planning.Specification!, "architecture-style", 1),
            ErrorCode.InvalidInput, Now);

        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => state.Revoke(1, hash, "APPROVE " + hash)));
        state.Revoke(1, hash, "REVOKE " + hash);
        Assert.Equal(DelegationStatus.Revoked, policy.Status);
        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => state.Revoke(1, hash, "REVOKE " + hash)));
    }

    [Fact]
    public void Authorization_needs_capability_operation_exact_policy_and_current_plan()
    {
        var state = Ready();
        var policy = Approved(state);
        var hash = policy.PolicySha256;

        state.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, 1, hash);
        state.Authorize(AgentRole.SoftwareEngineer, DelegatedOperation.WriteSource, 1, hash);

        Assert.Equal(ErrorCode.AgentCapabilityDenied, ErrorOf(() =>
            state.Authorize(AgentRole.SoftwareEngineer, DelegatedOperation.ScheduleWork, 1, hash)));
        Assert.Equal(ErrorCode.DelegationNotAuthorized, ErrorOf(() =>
            state.Authorize(AgentRole.LeadSoftwareEngineer, DelegatedOperation.ReviewCode, 1, hash)));
        Assert.Equal(ErrorCode.DelegationNotAuthorized, ErrorOf(() =>
            state.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, 2, hash)));
        Assert.Equal(ErrorCode.DelegationNotAuthorized, ErrorOf(() =>
            state.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, 1, Sha256Hex.Of("x").Value)));

        state.Planning.ProposeDecision(PlanningScenario.Proposal(state.Planning.Specification!, "architecture-style", 1),
            ErrorCode.InvalidInput, Now);
        Assert.Equal(ErrorCode.ArchitectureConflict, ErrorOf(() =>
            state.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, 1, hash)));

        state.Revoke(1, hash, "REVOKE " + hash);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, ErrorOf(() =>
            state.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, 1, hash)));
    }

    [Fact]
    public void Every_delegable_operation_maps_to_a_capability() =>
        Assert.All(Enum.GetValues<DelegatedOperation>(), op => DelegationPolicy.CapabilityFor(op));
}
