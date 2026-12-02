using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed class LedgerEvidence(NativeEvaluationEvidence evidence) : INativeEvaluationEvidenceReader
    {
        public NativeEvaluationEvidence? Evidence { get; set; } = evidence;

        public Task<NativeEvaluationEvidence?> ReadAsync(AppDbContext context, ProjectId projectId, string runId,
            string behavioralReviewId, CancellationToken cancellation)
        {
            Assert.NotNull(context.Database.CurrentTransaction);
            return Task.FromResult(Evidence);
        }
    }

    private async Task<(ProjectId Project, string Run, string Lease, NativeEvaluationIdentity Identity,
        LedgerEvidence Evidence, EfNativeEvaluationLedger Ledger)> NativeLedgerAsync()
    {
        var (project, run, lease) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        var input = EvaluationPlanningInput.Capture(source, StaticWebVerificationScope.Preview(source).ReviewBindingSha256!);
        var contract = Contract(input);
        var receipt = Reviewed(input, contract);
        var preview = Preview(input, contract);
        var identity = Bind(input, receipt, preview).Identity;
        var evidence = new LedgerEvidence(new NativeEvaluationEvidence(receipt.Id, receipt.ProjectId, receipt.State,
            receipt.EvaluatorSha256, receipt.ContractSha256, receipt.Contract, JsonSerializer.SerializeToElement(preview)));
        var ledger = new EfNativeEvaluationLedger(host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            evidence, new NativeEvaluationInspector(), TimeProvider.System);
        return (project, run, lease, identity, evidence, ledger);
    }

    [Fact]
    public async Task Native_ledger_round_trips_review_and_proposal_and_closes_authorization()
    {
        var (project, run, _, identity, _, ledger) = await NativeLedgerAsync();
        var request = HexId.New();
        var review = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId, identity.ReviewSha256, request, Token);
        Assert.Equal(NativeEvaluationReviewState.Previewed, review.State);
        var retry = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId, identity.ReviewSha256, request, Token);
        Assert.Equal(review.Id, retry.Id);
        await Assert.ThrowsAsync<DomainException>(() => ledger.ProposeAsync(project, review.Id, HexId.New(), Token));
        await ledger.AcknowledgeAsync(project, review.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token);
        var proposalRequest = HexId.New();
        var proposal = await ledger.ProposeAsync(project, review.Id, proposalRequest, Token);
        Assert.Equal(proposal.Id, (await ledger.ProposeAsync(project, review.Id, proposalRequest, Token)).Id);
        var error = await Assert.ThrowsAsync<DomainException>(() => ledger.AuthorizeClosedAsync(project, proposal.Id,
            "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256, Token));
        Assert.Equal(ErrorCode.EvaluationRuntimeUnqualified, error.Error);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var savedReview = await context.Set<NativeEvaluationReview>().SingleAsync(r => r.Id == review.Id, Token);
        var savedProposal = await context.Set<NativeExecutionProposal>().SingleAsync(p => p.Id == proposal.Id, Token);
        Assert.Equal(identity, savedReview.Identity);
        Assert.Equal(NativeEvaluationReviewState.Reviewed, savedReview.State);
        Assert.Equal(identity, savedProposal.Identity);
        Assert.Equal(proposal.AuthorizationSha256, savedProposal.AuthorizationSha256);
        Assert.Equal(NativeEvaluationProposalState.Proposed, savedProposal.State);
        Assert.False(savedProposal.ExecutionEnabled);
    }

    [Fact]
    public async Task Native_ledger_rejects_wrong_confirmation_foreign_project_and_conflicting_retry()
    {
        var (project, run, _, identity, _, ledger) = await NativeLedgerAsync();
        var request = HexId.New();
        await Assert.ThrowsAsync<DomainException>(() => ledger.StageReviewAsync(project, run, identity.BehavioralReviewId,
            identity.AdmissionSha256, request, Token));
        var review = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId, identity.ReviewSha256, request, Token);
        var other = await host.SeedProjectAsync();
        var foreign = await Assert.ThrowsAsync<DomainException>(() =>
            ledger.AcknowledgeAsync(other.Id, review.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token));
        Assert.Equal(ErrorCode.NotFound, foreign.Error);
        await Assert.ThrowsAsync<DomainException>(() => ledger.AcknowledgeAsync(project, review.Id,
            "REVIEW EVALUATION " + identity.AdmissionSha256, Token));
        await Assert.ThrowsAsync<DomainException>(() => ledger.StageReviewAsync(project, run, identity.BehavioralReviewId,
            identity.ReviewSha256, HexId.New(), Token));
        await ledger.AcknowledgeAsync(project, review.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token);
        var proposal = await ledger.ProposeAsync(project, review.Id, HexId.New(), Token);
        await Assert.ThrowsAsync<DomainException>(() => ledger.ProposeAsync(project, review.Id, HexId.New(), Token));
        Assert.Equal(ErrorCode.NotFound, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.RevokeProposalAsync(other.Id, proposal.Id, Token))).Error);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("revoked")]
    [InlineData("lineage")]
    public async Task Native_ledger_reconstructs_current_evidence_on_every_transition(string change)
    {
        var (project, run, lease, identity, evidence, ledger) = await NativeLedgerAsync();
        var review = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId, identity.ReviewSha256, HexId.New(), Token);
        await ledger.AcknowledgeAsync(project, review.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token);
        var proposal = await ledger.ProposeAsync(project, review.Id, HexId.New(), Token);
        if (change == "missing")
        {
            evidence.Evidence = null;
        }
        else if (change == "revoked")
        {
            evidence.Evidence = evidence.Evidence! with { State = "Revoked" };
        }
        else
        {
            await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("persistent lineage change").Value), Token);
        }

        var error = await Assert.ThrowsAsync<DomainException>(() => ledger.AuthorizeClosedAsync(project, proposal.Id,
            "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256, Token));
        Assert.NotEqual(ErrorCode.EvaluationRuntimeUnqualified, error.Error);
        await Assert.ThrowsAsync<DomainException>(() => ledger.ProposeAsync(project, review.Id, HexId.New(), Token));
    }

    [Fact]
    public async Task Native_ledger_cancellation_revokes_proposal_in_same_transaction()
    {
        var (project, run, _, identity, _, ledger) = await NativeLedgerAsync();
        var review = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId, identity.ReviewSha256, HexId.New(), Token);
        await ledger.AcknowledgeAsync(project, review.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token);
        var proposal = await ledger.ProposeAsync(project, review.Id, HexId.New(), Token);
        await ledger.CancelReviewAsync(project, review.Id, Token);
        await ledger.CancelReviewAsync(project, review.Id, Token);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Equal(NativeEvaluationReviewState.Cancelled,
            (await context.Set<NativeEvaluationReview>().SingleAsync(r => r.Id == review.Id, Token)).State);
        Assert.Equal(NativeEvaluationProposalState.Revoked,
            (await context.Set<NativeExecutionProposal>().SingleAsync(p => p.Id == proposal.Id, Token)).State);
        await Assert.ThrowsAsync<DomainException>(() => ledger.ProposeAsync(project, review.Id, HexId.New(), Token));
    }

    [Fact]
    public async Task Native_ledger_restart_interrupts_pending_records_without_replay()
    {
        var (project, run, _, identity, _, ledger) = await NativeLedgerAsync();
        var pending = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId, identity.ReviewSha256, HexId.New(), Token);
        var (other, otherRun, _, otherIdentity, _, otherLedger) = await NativeLedgerAsync();
        var review = await otherLedger.StageReviewAsync(other, otherRun, otherIdentity.BehavioralReviewId,
            otherIdentity.ReviewSha256, HexId.New(), Token);
        await otherLedger.AcknowledgeAsync(other, review.Id, "REVIEW EVALUATION " + otherIdentity.ReviewSha256, Token);
        var request = HexId.New();
        var proposal = await otherLedger.ProposeAsync(other, review.Id, request, Token);
        await ledger.RecoverAsync(Token);
        await ledger.RecoverAsync(Token);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Equal(NativeEvaluationReviewState.Interrupted,
            (await context.Set<NativeEvaluationReview>().SingleAsync(r => r.Id == pending.Id, Token)).State);
        Assert.Equal(NativeEvaluationReviewState.Reviewed,
            (await context.Set<NativeEvaluationReview>().SingleAsync(r => r.Id == review.Id, Token)).State);
        Assert.Equal(NativeEvaluationProposalState.Interrupted,
            (await context.Set<NativeExecutionProposal>().SingleAsync(p => p.Id == proposal.Id, Token)).State);
        await Assert.ThrowsAsync<DomainException>(() => otherLedger.ProposeAsync(other, review.Id, HexId.New(), Token));
        await Assert.ThrowsAsync<DomainException>(() => otherLedger.AuthorizeClosedAsync(other, proposal.Id,
            "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256, Token));
    }

    [Fact]
    public async Task Native_ledger_concurrent_proposals_have_one_database_owner()
    {
        var (project, run, _, identity, _, ledger) = await NativeLedgerAsync();
        var review = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId, identity.ReviewSha256, HexId.New(), Token);
        await ledger.AcknowledgeAsync(project, review.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> Compete() => Task.Run(async () =>
        {
            await start.Task;
            try
            {
                await ledger.ProposeAsync(project, review.Id, HexId.New(), Token);
                return true;
            }
            catch (DomainException exception) when (exception.Error == ErrorCode.IdempotencyConflict)
            {
                return false;
            }
        }, Token);
        var first = Compete();
        var second = Compete();
        start.SetResult();
        var results = await Task.WhenAll(first, second);
        Assert.Single(results, x => x);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Equal(1, await context.Set<NativeExecutionProposal>().CountAsync(p => p.ReviewId == review.Id, Token));
    }
}
