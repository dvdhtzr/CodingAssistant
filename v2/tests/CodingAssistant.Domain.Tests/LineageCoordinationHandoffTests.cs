using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Tests;

public sealed partial class DelegatedRepairGrantTests
{
    [Fact]
    public void Child_coordination_handoff_binds_exact_completed_cycle_without_consuming_another_admission()
    {
        var (authorization, session, cycle, convergence) = HandoffFixture();
        var childSessionId = HexId.New();
        var receipt = LineageCoordinationHandoff.Capture(authorization, session, childSessionId,
            cycle.Child!, cycle, convergence);
        Assert.Equal(authorization.ApprovalSha256, receipt.AuthorizationSha256);
        Assert.Equal(session.Id, receipt.PreviousSessionId);
        Assert.Equal(childSessionId, receipt.ChildSessionId);
        Assert.Equal(cycle.Child, receipt.Child);
        Assert.Equal(cycle.RecheckVerdictsSha256, receipt.RecheckVerdictsSha256);
        Assert.Equal(1, receipt.RemainingAdmissions);
        Assert.Equal(receipt.Digest(), LineageCoordinationHandoff.Capture(authorization, session,
            childSessionId, cycle.Child!, cycle, convergence).Digest());
        Assert.Single(authorization.Admissions());
        Assert.Equal(2, authorization.Revision);
        Assert.False(convergence.SourceWriteAuthorized);
        Assert.False(convergence.Verified);
    }

    [Fact]
    public void Retired_epoch_cannot_be_reused_and_historical_receipt_can_be_reconstructed()
    {
        var (authority, previous, cycle, convergence) = HandoffFixture();
        var receipt = LineageCoordinationHandoff.Capture(authority, previous, HexId.New(),
            cycle.Child!, cycle, convergence);
        var child = previous.Continue(receipt, Now.AddSeconds(1));
        Assert.Equal(CollaborationSessionState.Continued, previous.State);
        Assert.Equal(receipt.PreviousSessionRevision + 1, previous.Revision);
        Assert.Equal(CollaborationSessionState.AwaitingDecision, child.State);
        Assert.Equal(1, child.Revision);
        Assert.Equal(receipt.Child, child.Binding());
        Assert.Equal(receipt, LineageCoordinationHandoff.Reconstruct(authority, previous, child.Id,
            child.Binding(), cycle, convergence));
        Assert.Throws<DomainException>(() => previous.Continue(receipt, Now.AddSeconds(2)));
        child.Interrupt(Now.AddSeconds(2));
        Assert.Throws<DomainException>(() => child.RequireAwaitingDecision(1));
        Assert.Single(authority.Admissions());
    }

    [Fact]
    public void Child_coordination_handoff_refuses_wrong_child_failed_recheck_stale_epoch_and_revocation()
    {
        var (authorization, session, cycle, convergence) = HandoffFixture();
        var child = cycle.Child!;
        var id = HexId.New();
        var foreign = child with { RunId = HexId.New() };
        Assert.Throws<DomainException>(() => LineageCoordinationHandoff.Capture(authorization, session,
            id, foreign, cycle, convergence));
        Assert.Throws<DomainException>(() => LineageCoordinationHandoff.Capture(authorization, session,
            id, child, cycle with { RecheckState = JobState.Interrupted }, convergence));
        Assert.Throws<DomainException>(() => LineageCoordinationHandoff.Capture(authorization, session,
            id, child, cycle with { BindingSha256 = Sha256Hex.Of("wrong").Value }, convergence));
        Assert.Throws<DomainException>(() => LineageCoordinationHandoff.Capture(authorization, session,
            id, child, cycle, convergence with { RemainingAdmissions = 0 }));
        authorization.Revoke(authorization.Revision, authorization.ApprovalSha256,
            "REVOKE LINEAGE REPAIR " + authorization.ApprovalSha256, Now.AddSeconds(1));
        Assert.Throws<DomainException>(() => LineageCoordinationHandoff.Capture(authorization, session,
            id, child, cycle, convergence));

        var (active, stale, completed, next) = HandoffFixture();
        stale.Interrupt(Now.AddSeconds(1));
        Assert.Throws<DomainException>(() => LineageCoordinationHandoff.Capture(active, stale,
            id, completed.Child!, completed, next));
    }

    private static (LineageRepairAuthorization, CollaborationSession, LineageCycleEvidence,
        LineageConvergenceDecision) HandoffFixture()
    {
        var (source, session, policy) = Ready();
        var scope = LineageRepairScope.Preview(HexId.New(), session, session.Binding(), policy,
            source, ["index.html"], 2);
        var concerns = new[] { Concern("a"), Concern("b") };
        var cycle = Cycle(scope, scope.Root.Source, 1, RepairStrategies.Primary, concerns[1..]);
        var approval = new LineageRepairApproval(scope, cycle.Binding.ProposalId, cycle.Binding.ProposalSha256,
            cycle.Binding.TriageSha256, cycle.Binding.TriageRevision, concerns);
        var hash = approval.Digest();
        var authority = LineageRepairAuthorization.Approve(approval, hash, "AUTHORIZE LINEAGE REPAIR " + hash, Now);
        var origin = new DelegatedRepairOrigin(scope.Root.GrantId, scope.Root.Digest(), scope.Root.SessionId,
            scope.Root.SessionRevision, HexId.New(), Sha256Hex.Of("admission").Value, new LineageRepairOrigin(hash, 1));
        var binding = cycle.Binding with { DelegatedOrigin = origin };
        cycle = cycle with { Binding = binding, BindingSha256 = binding.Digest() };
        authority.Consume(LineageConvergence.Evaluate(scope, scope.Digest(), concerns, []),
            cycle.JobId, binding, cycle.Strategy, session.Id, session.Revision);
        return (authority, session, cycle, LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [cycle]));
    }
}
