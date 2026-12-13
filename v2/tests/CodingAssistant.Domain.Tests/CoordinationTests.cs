using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class CoordinationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Hash = Sha256Hex.Of("fixture").Value;

    private static CoordinationGrantBinding Planning() => new(
        1, HexId.New(), HexId.New(), 1, CoordinationPhase.Planning,
        new(1, Hash, 0, null, 0, 0, null, null, null, null, null),
        [.. CoordinationOperations.For(CoordinationPhase.Planning)],
        [.. CoordinationOperations.ModelRoles(CoordinationPhase.Planning).Select(role => new CoordinationModel(role, "fixture:7b", Hash))],
        CoordinationGrantBinding.OrdinaryContext, Now, Now.AddHours(1));

    private static CoordinationGrant Approve(CoordinationGrantBinding binding)
    {
        var grant = CoordinationGrant.Propose(binding);
        grant.Approve(1, grant.BindingSha256, "APPROVE COORDINATION " + grant.BindingSha256, Now);
        return grant;
    }

    private static CoordinationIntentBinding Step(CoordinationGrant grant) => new(
        1, grant.ProjectId.Value, grant.Id, grant.Revision, grant.BindingSha256,
        CoordinationOperation.DraftSpecification, Hash, Hash, HexId.New(),
        AgentRole.ProductOwner, "fixture:7b", Hash, null);

    [Fact]
    public void Proposal_is_not_authority_and_requires_exact_approval()
    {
        var grant = CoordinationGrant.Propose(Planning());
        Assert.Throws<DomainException>(() => CoordinationIntent.Reserve(grant, Step(grant), Now));
        Assert.Throws<DomainException>(() => grant.Approve(2, grant.BindingSha256, "APPROVE COORDINATION " + grant.BindingSha256, Now));
        Assert.Throws<DomainException>(() => grant.Approve(1, grant.BindingSha256, "APPROVE " + grant.BindingSha256, Now));
        grant.Approve(1, grant.BindingSha256, "APPROVE COORDINATION " + grant.BindingSha256, Now);
        Assert.Equal(CoordinationGrantState.Approved, grant.State);
        Assert.Equal(grant.BindingSha256, grant.Binding().Digest());
    }

    [Fact]
    public void Grant_cannot_expand_operations_models_or_expiry()
    {
        var binding = Planning();
        Assert.Throws<DomainException>(() => CoordinationGrant.Propose(binding with { ExpiresUtc = Now.AddHours(25) }));
        Assert.Throws<DomainException>(() => CoordinationGrant.Propose(binding with { ContextMode = "MCP" }));
        Assert.Throws<DomainException>(() => CoordinationGrant.Propose(binding with { Operations = [CoordinationOperation.AdmitInitialSource] }));
        Assert.Throws<DomainException>(() => CoordinationGrant.Propose(binding with { Models = [new(AgentRole.ProductOwner, "remote/foo", Hash)] }));
        Assert.Throws<DomainException>(() => CoordinationGrant.Propose(binding with { Phase = CoordinationPhase.SourceAndReview }));
    }

    [Fact]
    public void Intent_requires_exact_scope_role_model_and_one_attempt()
    {
        var grant = Approve(Planning());
        var step = Step(grant);
        Assert.Throws<DomainException>(() => CoordinationIntent.Reserve(grant, step with { ProjectId = HexId.New() }, Now));
        Assert.Throws<DomainException>(() => CoordinationIntent.Reserve(grant, step with { Role = AgentRole.SoftwareEngineer }, Now));
        Assert.Throws<DomainException>(() => CoordinationIntent.Reserve(grant, step with { ModelDigest = Sha256Hex.Of("other").Value }, Now));
        var intent = CoordinationIntent.Reserve(grant, step, Now);
        Assert.Equal(step.RequestId(), intent.Id);
        Assert.Throws<DomainException>(() => intent.Succeed(grant, step.JobId, 2, Hash, Now));
        Assert.Throws<DomainException>(() => intent.Succeed(grant, HexId.New(), 1, Hash, Now));
        intent.Succeed(grant, step.JobId, 1, Hash, Now);
        Assert.Equal(CoordinationIntentState.Succeeded, intent.State);
        Assert.Throws<DomainException>(() => intent.Succeed(grant, step.JobId, 1, Hash, Now));
    }

    [Fact]
    public void Revocation_and_expiry_fence_reserved_results()
    {
        var grant = Approve(Planning());
        var step = Step(grant);
        var intent = CoordinationIntent.Reserve(grant, step, Now);
        Assert.Throws<DomainException>(() => intent.Succeed(grant, step.JobId, 1, Hash, grant.ExpiresUtc));
        grant.Revoke(1, grant.BindingSha256, "REVOKE COORDINATION " + grant.BindingSha256, Now);
        Assert.Throws<DomainException>(() => intent.Succeed(grant, step.JobId, 1, Hash, Now));
        intent.Stop(grant, CoordinationIntentState.Cancelled, CoordinationStopReason.OwnerStopped, Now);
        Assert.Equal(CoordinationIntentState.Cancelled, intent.State);
        Assert.Null(intent.ResultSha256);
    }

    [Fact]
    public void Initial_source_requires_separate_admission_reference()
    {
        var binding = Planning() with
        {
            Phase = CoordinationPhase.SourceAndReview,
            Baseline = new(1, Hash, 5, new(1, Hash), 1, 1, new(1, Hash, "one"), new(1, Hash, "two"), Hash, new(1, Hash), null),
            Operations = [.. CoordinationOperations.For(CoordinationPhase.SourceAndReview)],
            Models = [.. CoordinationOperations.ModelRoles(CoordinationPhase.SourceAndReview).Select(role => new CoordinationModel(role, "fixture:7b", Hash))],
        };
        var grant = Approve(binding);
        var step = Step(grant) with { Operation = CoordinationOperation.AdmitInitialSource, Role = AgentRole.SoftwareEngineer };
        Assert.Throws<DomainException>(() => CoordinationIntent.Reserve(grant, step, Now));
        Assert.Equal(CoordinationOperation.AdmitInitialSource,
            CoordinationIntent.Reserve(grant, step with { SourceAdmissionSha256 = Hash }, Now).Operation);
    }
}
