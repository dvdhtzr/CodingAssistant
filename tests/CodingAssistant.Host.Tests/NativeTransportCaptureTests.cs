using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class NativeTransportCaptureTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    private async Task<(ProjectId Project, string Run, string Lease, NativeEvaluationReview Review,
        NativeExecutionProposal Proposal, LedgerEvidence Evidence, EfNativeEvaluationLedger Ledger)> TransportLedgerAsync()
    {
        var (project, run, lease, identity, evidence, ledger) = await NativeLedgerAsync();
        var review = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId,
            identity.ReviewSha256, HexId.New(), Token);
        await ledger.AcknowledgeAsync(project, review.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token);
        var proposal = await ledger.ProposeAsync(project, review.Id, HexId.New(), Token);
        return (project, run, lease, review, proposal, evidence, ledger);
    }

    [Fact]
    public async Task Transport_capture_reconstructs_exact_archive_and_legacy_wire_inputs_from_database()
    {
        var (project, run, _, review, proposal, _, ledger) = await TransportLedgerAsync();
        var captured = await ledger.CaptureTransportAsync(project, proposal.Id, Token);
        Assert.Equal(captured, await ledger.CaptureTransportAsync(project, proposal.Id, Token));
        Assert.Equal(proposal.Id, captured.ProposalId);
        Assert.Equal(proposal.AuthorizationSha256, captured.AuthorizationSha256);
        Assert.Equal(review.Identity, captured.Identity);
        Assert.Equal(Sha256Hex.Of(Convert.FromBase64String(captured.ArchiveBase64)).Value, captured.Identity.ArchiveSha256);
        using var scope = JsonDocument.Parse(captured.ScopeJson);
        Assert.Equal(project.Value, Field(scope.RootElement, "taskId"));
        Assert.Equal(run, Field(scope.RootElement, "engineeringRunId"));
        Assert.Equal(captured.Identity.SourceFingerprint, Field(scope.RootElement, "sourceFingerprint"));
        Assert.Equal(captured.Identity.LineageSha256, Field(scope.RootElement, "lineageSha256"));
        Assert.False(scope.RootElement.GetProperty("executionEnabled").GetBoolean());
        Assert.Equal(captured.AssetCount, scope.RootElement.GetProperty("files").GetArrayLength());
        using var criteria = JsonDocument.Parse(captured.CriteriaJson);
        Assert.Equal(new[] { "note-storage:1", "notes-page:1" },
            criteria.RootElement.EnumerateArray().Select(c => Field(c, "id")).ToArray());
        Assert.Equal(new[] { "Notes survive a page reload", "The page lists saved notes" },
            criteria.RootElement.EnumerateArray().Select(c => Field(c, "text")).ToArray());
        Assert.False(captured.ExecutionEnabled);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("revoked")]
    [InlineData("lineage")]
    [InlineData("cancelled")]
    [InlineData("foreign")]
    public async Task Transport_capture_rejects_changed_review_lineage_proposal_or_owner(string change)
    {
        var (project, _, lease, review, proposal, evidence, ledger) = await TransportLedgerAsync();
        _ = await ledger.CaptureTransportAsync(project, proposal.Id, Token);
        if (change == "missing")
        {
            evidence.Evidence = null;
        }
        else if (change == "revoked")
        {
            evidence.Evidence = evidence.Evidence! with { State = "Revoked" };
        }
        else if (change == "lineage")
        {
            await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ResponseSha256, EvaluationHash("changed transport lineage")), Token);
        }
        else if (change == "cancelled")
        {
            await ledger.CancelReviewAsync(project, review.Id, Token);
        }
        else
        {
            project = (await host.SeedProjectAsync()).Id;
        }

        await Assert.ThrowsAsync<DomainException>(() => ledger.CaptureTransportAsync(project, proposal.Id, Token));
    }
}
