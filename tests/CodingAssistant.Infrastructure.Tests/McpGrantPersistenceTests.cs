using CodingAssistant.Application.Capabilities;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class McpGrantPersistenceTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private IMcpFixtureGrantStore Grants => db.Get<IMcpFixtureGrantStore>();
    private const string SelectionText = """{"tool":"lookup_fixture_fact","factId":"journal"}""";

    private async Task<McpCapabilityGrant> SeedAsync()
    {
        var project = Project.Create(HexId.New(), "MCP fixture", "objective", DateTimeOffset.UtcNow);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.Projects.Add(project);
        await context.SaveChangesAsync(Token);
        var binding = new McpFixtureGrant(project.Id, HexId.New(), AgentRole.SoftwareEngineer,
            McpFixtureGrant.QualificationPurpose, 5197, "qwen3.5:9b", Sha256Hex.Of("fixture-model").Value);
        return await Grants.ApproveAsync(binding, binding.Confirmation(), Token);
    }

    private async Task<McpFixtureInvocation> BeginAsync(McpCapabilityGrant row)
    {
        var invocation = new McpFixtureInvocation(row.ProjectId, row.GrantId, row.ApprovalSha256, HexId.New());
        _ = await Grants.BeginAsync(invocation, invocation.Confirmation(), Token);
        return invocation;
    }

    [Fact]
    public async Task Accepted_receipts_are_required_and_bound_to_exact_project_invocation_and_response()
    {
        var row = await SeedAsync();
        var other = await SeedAsync();
        var invocation = await BeginAsync(row);
        Assert.Throws<DomainException>(() => row.Binding().Require("wrong"));
        await Assert.ThrowsAsync<DomainException>(() => Grants.BeginAsync(invocation, invocation.Confirmation(), Token));
        await Assert.ThrowsAsync<DomainException>(() => Grants.ReadAsync(other.ProjectId, row.GrantId, Token));
        await Assert.ThrowsAsync<DomainException>(() => Grants.AdmitDispatchAsync(invocation, HexId.New(), SelectionText, Token));
        var wrong = await ReceiptAsync(other, invocation.SelectionReference, invocation.Digest(), SelectionText);
        await Assert.ThrowsAsync<DomainException>(() => Grants.AdmitDispatchAsync(invocation, wrong, SelectionText, Token));
        var wrongReference = await ReceiptAsync(row, "engineering:fake", invocation.Digest(), SelectionText);
        await Assert.ThrowsAsync<DomainException>(() => Grants.AdmitDispatchAsync(invocation, wrongReference, SelectionText, Token));
        var selection = await ReceiptAsync(row, invocation.SelectionReference, invocation.Digest(), SelectionText);
        await Assert.ThrowsAsync<DomainException>(() => Grants.AdmitDispatchAsync(invocation, selection, SelectionText + " ", Token));
        await Grants.AdmitDispatchAsync(invocation, selection, SelectionText, Token);
        await Assert.ThrowsAsync<DomainException>(() => Grants.AdmitDispatchAsync(invocation, selection, SelectionText, Token));

        var argument = McpFixtureSelection.Parse(SelectionText).ArgumentSha256();
        var result = Sha256Hex.Of("private fixture result").Value;
        await Grants.RecordResultAsync(invocation, argument, result, Token);
        var answer = """{"fact":"private fixture result"}""";
        var continuation = await ReceiptAsync(row, invocation.ContinuationReference, invocation.ContinuationDigest(result), answer);
        await Assert.ThrowsAsync<DomainException>(() => Grants.CompleteAsync(invocation, Sha256Hex.Of("different").Value,
            continuation, Sha256Hex.Of(answer).Value, Token));
        await Grants.CompleteAsync(invocation, result, continuation, Sha256Hex.Of(answer).Value, Token);
        var saved = await Grants.ReadAsync(row.ProjectId, row.GrantId, Token);
        Assert.Equal(McpGrantState.Completed, saved.State);
        Assert.Equal(selection, saved.SelectionLeaseId);
        Assert.Equal(result, saved.ResultSha256);
        Assert.Equal(continuation, saved.ContinuationLeaseId);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        var events = await context.ActivityEvents.Where(e => e.ProjectId == row.ProjectId && e.ReferenceId == row.GrantId)
            .OrderBy(e => e.Sequence).ToListAsync(Token);
        Assert.Equal(new[] { "McpFixtureGrantApproved", "McpFixtureInvocationAdmitted", "McpFixtureDispatchAdmitted",
            "McpFixtureResultRecorded", "McpFixtureInvocationCompleted" }, events.Select(e => e.Kind));
        Assert.All(events, e => Assert.DoesNotContain("private fixture result", e.PayloadJson));
        Assert.All(events, e => Assert.DoesNotContain(SelectionText, e.PayloadJson));
        await Assert.ThrowsAsync<DomainException>(() => Grants.ApproveAsync(row.Binding(), row.Binding().Confirmation(), Token));
    }

    [Fact]
    public async Task Revocation_and_restart_are_terminal_even_after_dispatch()
    {
        var row = await SeedAsync();
        var invocation = await BeginAsync(row);
        var lease = await ReceiptAsync(row, invocation.SelectionReference, invocation.Digest(), SelectionText);
        await Grants.AdmitDispatchAsync(invocation, lease, SelectionText, Token);
        await Grants.RecoverAsync(Token);
        var stopped = await Grants.ReadAsync(row.ProjectId, row.GrantId, Token);
        Assert.Equal(McpGrantState.Interrupted, stopped.State);
        Assert.Equal(lease, stopped.SelectionLeaseId);
        await Assert.ThrowsAsync<DomainException>(() => Grants.RecordResultAsync(invocation,
            McpFixtureSelection.Parse(SelectionText).ArgumentSha256(), Sha256Hex.Of("result").Value, Token));
        await Assert.ThrowsAsync<DomainException>(() => Grants.BeginAsync(invocation, invocation.Confirmation(), Token));

        var other = await SeedAsync();
        var second = await BeginAsync(other);
        await Grants.RevokeAsync(other.ProjectId, other.GrantId, other.ApprovalSha256, other.RevocationConfirmation(), Token);
        await Assert.ThrowsAsync<DomainException>(() => Grants.RequirePhaseAsync(second, McpGrantState.Selecting, Token));
        var revoked = await Grants.ReadAsync(other.ProjectId, other.GrantId, Token);
        Assert.NotNull(revoked.RevokedUtc);
        Assert.Equal(second.Digest(), revoked.InvocationSha256);
        Assert.Equal(McpGrantState.Failed, revoked.State);
    }

    private async Task<string> ReceiptAsync(McpCapabilityGrant row, string reference, string input, string answer)
    {
        var now = DateTimeOffset.UtcNow;
        var lease = InferenceLease.Start(row.ProjectId, AgentRole.SoftwareEngineer, reference, input, row.Model, now);
        lease.Observe(new ResponseObservation(row.ModelDigest, row.ModelDigest, Sha256Hex.Of(answer).Value));
        lease.Finish(InferenceLeaseState.ResponseAccepted, now);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.InferenceLeases.Add(lease);
        context.ActivityEvents.Add(ActivityEvent.Create(row.ProjectId, "OllamaResponseAccepted", now,
            new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "OllamaRequest", ReferenceId: lease.Id,
                SourceSha256: input, Model: row.Model)));
        await context.SaveChangesAsync(Token);
        return lease.Id;
    }
}
