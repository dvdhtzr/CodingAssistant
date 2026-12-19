using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class McpCapabilityGrantTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static McpCapabilityGrant Grant()
    {
        var binding = new McpFixtureGrant(ProjectId.New(), HexId.New(), AgentRole.SoftwareEngineer,
            McpFixtureGrant.QualificationPurpose, 5197, "qwen3.5:9b", Sha256Hex.Of("model").Value);
        return McpCapabilityGrant.Approve(binding, binding.Confirmation(), Now);
    }

    private static McpFixtureInvocation Invocation(McpCapabilityGrant grant) =>
        new(grant.ProjectId, grant.GrantId, grant.ApprovalSha256, HexId.New());

    [Fact]
    public void Exact_invocation_and_dispatch_are_single_use_and_bound_to_result()
    {
        var grant = Grant();
        var invocation = Invocation(grant);
        Assert.Throws<DomainException>(() => grant.Begin(invocation, grant.Binding().Confirmation()));
        Assert.Throws<DomainException>(() => grant.Begin(invocation with { InvocationId = HexId.New() }, invocation.Confirmation()));
        grant.Begin(invocation, invocation.Confirmation());
        Assert.Throws<DomainException>(() => grant.Begin(invocation, invocation.Confirmation()));
        var selection = McpFixtureSelection.Parse("""{"tool":"lookup_fixture_fact","factId":"journal"}""");
        var selectionLease = HexId.New();
        grant.AdmitDispatch(invocation, selectionLease, selection);
        Assert.Throws<DomainException>(() => grant.AdmitDispatch(invocation, selectionLease, selection));
        var result = Sha256Hex.Of("fixture fact").Value;
        Assert.Throws<DomainException>(() => grant.RecordResult(invocation, Sha256Hex.Of("other").Value, result));
        grant.RecordResult(invocation, selection.ArgumentSha256(), result);
        Assert.Throws<DomainException>(() => grant.Complete(invocation, result, selectionLease, result, Now));
        grant.Complete(invocation, result, HexId.New(), Sha256Hex.Of("answer").Value, Now);
        Assert.Equal(McpGrantState.Completed, grant.State);
        Assert.NotNull(grant.ContinuationLeaseId);
        var successor = Invocation(grant);
        Assert.Throws<DomainException>(() => grant.Begin(successor, successor.Confirmation()));
    }

    [Fact]
    public void Revocation_and_restart_prevent_continuation_without_erasing_claim()
    {
        var grant = Grant();
        var invocation = Invocation(grant);
        grant.Begin(invocation, invocation.Confirmation());
        grant.Revoke(grant.RevocationConfirmation(), Now);
        Assert.NotNull(grant.RevokedUtc);
        Assert.Equal(invocation.Digest(), grant.InvocationSha256);
        Assert.Throws<DomainException>(() => grant.RequirePhase(invocation, McpGrantState.Selecting));
        var other = Grant();
        var attempt = Invocation(other);
        other.Begin(attempt, attempt.Confirmation());
        other.Stop(true, Now);
        Assert.Equal(McpGrantState.Interrupted, other.State);
        Assert.Throws<DomainException>(() => other.Begin(attempt, attempt.Confirmation()));
    }

    [Theory]
    [InlineData("""{"tool":"lookup_fixture_fact","factId":"../private"}""")]
    [InlineData("""{"tool":"lookup_fixture_fact","factId":"journal","projectId":"other"}""")]
    [InlineData("""{"tool":"lookup_fixture_fact","factId":"journal","factId":"storage"}""")]
    [InlineData("""{"tool":"shell","factId":"journal"}""")]
    [InlineData("""{"tool":"lookup_fixture_fact","factId":1}""")]
    public void Model_selection_cannot_expand_authority(string json) =>
        Assert.Throws<DomainException>(() => McpFixtureSelection.Parse(json));
}
