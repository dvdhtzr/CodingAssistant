using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Tests;

public sealed partial class DelegatedRepairGrantTests
{
    private static LineageRepairScope LineageScope(int budget)
    {
        var (source, session, policy) = Ready();
        return LineageRepairScope.Preview(HexId.New(), session, session.Binding(), policy, source, ["index.html"], budget);
    }

    private static LineageConcern Concern(string name, string path = "index.html") =>
        new(Sha256Hex.Of(name).Value, path);

    private static LineageCycleEvidence Cycle(LineageRepairScope scope, CollaborationBinding parent, int admission,
        string strategy, IReadOnlyList<LineageConcern> remaining)
    {
        var hash = Sha256Hex.Of("fixture").Value;
        var child = parent with
        {
            RunId = HexId.New(),
            SourceSha256 = Sha256Hex.Of("source " + admission).Value,
            LineageSha256 = Sha256Hex.Of("lineage " + admission).Value,
        };
        var binding = new RepairCycleBinding(parent.ProjectId.Value, HexId.New(), hash, hash, 1, HexId.New(),
            hash, hash, "LeadSoftwareEngineer", parent.RunId, parent.SourceSha256, parent.LineageSha256,
            child.RunId, parent.PlanSha256, hash, hash, ["index.html"], "qwen2.5-coder:14b", hash);
        return new(admission, HexId.New(), scope.Digest(), binding, binding.Digest(), strategy, JobState.Succeeded,
            child, HexId.New(), hash, hash, JobState.Succeeded, remaining);
    }

    [Fact]
    public void Lineage_authority_is_separate_and_bounded_by_owner_budget()
    {
        var scope = LineageScope(2);
        scope.RequireApproval(scope.Digest(), "AUTHORIZE LINEAGE REPAIR " + scope.Digest());
        Assert.Throws<DomainException>(() => scope.RequireApproval(scope.Root.Digest(), "AUTHORIZE REPAIR " + scope.Root.Digest()));
        Assert.Throws<DomainException>(() => LineageScope(0));
        Assert.Throws<DomainException>(() => LineageScope(9));
        var concerns = new[] { Concern("a"), Concern("b"), Concern("c") };
        var first = Cycle(scope, scope.Root.Source, 1, RepairStrategies.Primary, concerns[1..]);
        var next = LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first]);
        Assert.Equal("Ready", next.State);
        Assert.Equal(1, next.RemainingAdmissions);
        Assert.Equal(first.Child, next.Current);
        var second = Cycle(scope, next.Current, 2, RepairStrategies.Primary, concerns[2..]);
        var stopped = LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first, second]);
        Assert.Equal("Escalated", stopped.State);
        Assert.Equal("BudgetExhausted", stopped.Reason);
        Assert.Equal(2, stopped.ConsumedAdmissions);
        Assert.Equal(0, stopped.RemainingAdmissions);
        Assert.False(stopped.SourceWriteAuthorized);
        Assert.False(stopped.Verified);
        var third = Cycle(scope, stopped.Current, 3, RepairStrategies.Primary, []);
        Assert.Throws<DomainException>(() => LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first, second, third]));
    }

    [Fact]
    public void Durable_lineage_ledger_counts_admissions_and_revocation_never_refunds()
    {
        var scope = LineageScope(2);
        var concerns = new[] { Concern("a"), Concern("b") };
        var cycle = Cycle(scope, scope.Root.Source, 1, RepairStrategies.Primary, concerns[1..]);
        var approval = new LineageRepairApproval(scope, cycle.Binding.ProposalId, cycle.Binding.ProposalSha256,
            cycle.Binding.TriageSha256, cycle.Binding.TriageRevision, concerns);
        var hash = approval.Digest();
        var authorization = LineageRepairAuthorization.Approve(approval, hash, "AUTHORIZE LINEAGE REPAIR " + hash, Now);
        var origin = new DelegatedRepairOrigin(scope.Root.GrantId, scope.Root.Digest(), scope.Root.SessionId,
            scope.Root.SessionRevision, HexId.New(), Sha256Hex.Of("admission").Value, new LineageRepairOrigin(hash, 1));
        var binding = cycle.Binding with { DelegatedOrigin = origin };
        var ready = LineageConvergence.Evaluate(scope, scope.Digest(), concerns, []);
        authorization.Consume(ready, cycle.JobId, binding, cycle.Strategy, scope.Root.SessionId, scope.Root.SessionRevision);
        authorization.RequireConsumed(cycle.JobId, binding);
        Assert.Equal(2, authorization.Revision);
        Assert.Equal(cycle.JobId, Assert.Single(authorization.Admissions()).JobId);
        Assert.Throws<DomainException>(() => authorization.Consume(ready, HexId.New(), binding, cycle.Strategy,
            scope.Root.SessionId, scope.Root.SessionRevision));
        authorization.Revoke(2, hash, "REVOKE LINEAGE REPAIR " + hash, Now.AddSeconds(1));
        Assert.Equal(3, authorization.Revision);
        Assert.Single(authorization.Admissions());
        Assert.Throws<DomainException>(() => authorization.RequireConsumed(cycle.JobId, binding));
    }

    [Fact]
    public void Lineage_allows_one_alternate_strategy_then_escalates_without_progress()
    {
        var scope = LineageScope(8);
        var concerns = new[] { Concern("a") };
        var first = Cycle(scope, scope.Root.Source, 1, RepairStrategies.Primary, concerns);
        var next = LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first]);
        Assert.Equal(RepairStrategies.Alternate, next.NextStrategy);
        var second = Cycle(scope, next.Current, 2, RepairStrategies.Alternate, concerns);
        var stopped = LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first, second]);
        Assert.Equal("Escalated", stopped.State);
        Assert.Equal("NoProgressAfterStrategyChange", stopped.Reason);
        Assert.Null(stopped.NextStrategy);
        var wrong = second with { Strategy = RepairStrategies.Primary };
        Assert.Throws<DomainException>(() => LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first, wrong]));
    }

    [Fact]
    public void Lineage_refuses_forks_repeated_jobs_and_scope_expansion()
    {
        var scope = LineageScope(8);
        var concerns = new[] { Concern("a"), Concern("b") };
        var first = Cycle(scope, scope.Root.Source, 1, RepairStrategies.Primary, concerns[1..]);
        var fork = Cycle(scope, scope.Root.Source, 2, RepairStrategies.Primary, []);
        Assert.Throws<DomainException>(() => LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first, fork]));
        var next = Cycle(scope, first.Child!, 2, RepairStrategies.Primary, []) with { JobId = first.JobId };
        Assert.Throws<DomainException>(() => LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first, next]));
        var escaped = first with { RemainingConcerns = [Concern("new concern", "app.js")] };
        var stopped = LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [escaped]);
        Assert.Equal("Escalated", stopped.State);
        Assert.Equal("ConcernOutsideApprovedScope", stopped.Reason);
    }

    [Theory]
    [InlineData(JobState.Queued, "RepairInFlight")]
    [InlineData(JobState.Failed, "Escalated")]
    [InlineData(JobState.Interrupted, "Escalated")]
    [InlineData(JobState.Cancelled, "Escalated")]
    public void Unsuccessful_or_inflight_admissions_consume_budget_without_continuing(JobState jobState, string expected)
    {
        var scope = LineageScope(8);
        var concerns = new[] { Concern("a") };
        var first = Cycle(scope, scope.Root.Source, 1, RepairStrategies.Primary, concerns) with
        {
            State = jobState,
            Child = null,
            RecheckJobId = null,
            RecheckBindingSha256 = null,
            RecheckVerdictsSha256 = null,
            RecheckState = null,
            RemainingConcerns = null,
        };
        var result = LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first]);
        Assert.Equal(expected, result.State);
        Assert.Equal(1, result.ConsumedAdmissions);
        Assert.Null(result.NextStrategy);
    }

    [Fact]
    public void Static_convergence_is_not_verified_delivery_even_at_last_admission()
    {
        var scope = LineageScope(1);
        var concerns = new[] { Concern("a") };
        var first = Cycle(scope, scope.Root.Source, 1, RepairStrategies.Primary, []);
        var waiting = first with
        {
            RecheckJobId = null,
            RecheckBindingSha256 = null,
            RecheckVerdictsSha256 = null,
            RecheckState = null,
            RemainingConcerns = null,
        };
        Assert.Equal("AwaitingIndependentRecheck", LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [waiting]).State);
        var done = LineageConvergence.Evaluate(scope, scope.Digest(), concerns, [first]);
        Assert.Equal("StaticConcernsAddressed", done.State);
        Assert.False(done.Verified);
        Assert.False(done.ExecutionEnabled);
        Assert.Null(done.NextStrategy);
    }
}
