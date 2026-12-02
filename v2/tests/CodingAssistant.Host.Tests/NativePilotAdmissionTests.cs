using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class NativePilotAdmissionTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string EvaluationHash(string text) => Sha256Hex.Of(text).Value;

    private static string EvaluatorHash => EvaluationHash("synthetic evaluator");

    private sealed class PilotLedgerEvidence(NativeEvaluationIdentity identity) : INativePilotEvidenceReader
    {
        public string Binding { get; set; } = EvaluationHash("historical inspector pins");
        public JsonObject History { get; } = CreateHistory();
        public string? TamperField { get; set; }

        private static JsonObject CreateHistory()
        {
            var history = PilotQualificationFixture.Report();
            var build = history["buildQualification"]!;
            history["policy"]!["evaluatorSha256"] = EvaluatorHash;
            build["policy"]!["evaluatorSha256"] = EvaluatorHash;
            history["policySha256"] = EvaluationHash(history["policy"]!.ToJsonString());
            build["policySha256"] = EvaluationHash(build["policy"]!.ToJsonString());
            foreach (var stage in new[] { "dispatchQualification", "jobQualification", "jobIoQualification" })
            {
                history[stage]!["policySha256"] = build["policySha256"]!.DeepClone();
            }

            PilotQualificationFixture.Rechain(history);
            return history;
        }

        public Task<NativePilotEvidence?> ReadAsync(AppDbContext context, string proposalId, string attemptId,
            CancellationToken cancellation)
        {
            Assert.NotNull(context.Database.CurrentTransaction);
            var build = History["buildQualification"]!;
            var transport = JsonSerializer.SerializeToNode(new
            {
                schemaVersion = 1,
                status = "CANDIDATE_TRANSPORT_PREPARED_ONLY",
                attemptId,
                admissionSha256 = identity.AdmissionSha256,
                candidateSha256 = identity.CandidateSha256,
                archiveSha256 = identity.ArchiveSha256,
                completeEvidenceSha256 = History["dispatchEvidenceSha256"]!.GetValue<string>(),
                policySha256 = build["policySha256"]!.GetValue<string>(),
                adapterSha256 = build["policy"]!["adapterSha256"]!.GetValue<string>(),
                evaluatorSha256 = identity.EvaluatorSha256,
                engineId = History["engineId"]!.GetValue<string>(),
                sourceFingerprint = identity.SourceFingerprint,
                assetCount = 1,
                payloadSha256 = EvaluationHash("payload"),
                transportSha256 = EvaluationHash("transport"),
                transportBytes = 100,
                executionEnabled = false,
                runtimeQualified = false,
                generatedArtifactVerified = false,
            })!.AsObject();
            if (TamperField is not null)
            {
                transport[TamperField] = EvaluationHash("substitution");
            }

            return Task.FromResult<NativePilotEvidence?>(new NativePilotEvidence(Binding,
                JsonSerializer.SerializeToElement(History), transport.ToJsonString()));
        }
    }

    private async Task<(ProjectId Project, string Run, string Lease, NativeEvaluationReview Review,
        NativeExecutionProposal Proposal, EfNativeEvaluationLedger Ledger, PilotLedgerEvidence Evidence)> PilotLedgerAsync()
    {
        var (project, run, lease, identity, _, ledger) = await new VerificationScopeTests(host).NativeLedgerAsync();
        var review = await ledger.StageReviewAsync(project, run, identity.BehavioralReviewId,
            identity.ReviewSha256, HexId.New(), Token);
        await ledger.AcknowledgeAsync(project, review.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token);
        var proposal = await ledger.ProposeAsync(project, review.Id, HexId.New(), Token);
        return (project, run, lease, review, proposal, ledger, new PilotLedgerEvidence(identity));
    }

    [Fact]
    public async Task Native_admission_persists_exact_retry_and_never_authorizes()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var request = HexId.New();
        var attempt = HexId.New();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, request, attempt, evidence, Token);
        Assert.Equal(NativePilotAdmissionState.Prepared, admission.State);
        Assert.Equal(admission.Id, (await ledger.PrepareAdmissionAsync(project, proposal.Id, request, attempt, evidence, Token)).Id);
        Assert.Equal(ErrorCode.PilotAdmissionConfirmationRequired, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.AuthorizeAdmissionClosedAsync(project, admission.Id, "AUTHORIZE PILOT " + proposal.AuthorizationSha256, evidence, Token))).Error);
        Assert.Equal(ErrorCode.EvaluationRuntimeUnqualified, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.AuthorizeAdmissionClosedAsync(project, admission.Id, "AUTHORIZE PILOT " + admission.ConsentSha256, evidence, Token))).Error);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var saved = await context.NativePilotAdmissions.SingleAsync(a => a.Id == admission.Id, Token);
        Assert.Equal(admission.ConsentSha256, saved.ConsentSha256);
        Assert.Equal(attempt, saved.AttemptId);
        Assert.Equal(NativePilotAdmissionState.Prepared, saved.State);
        Assert.False(saved.ExecutionEnabled);
        Assert.False((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == attempt, Token)).CleanupPending);
    }

    [Fact]
    public async Task Native_admission_rejects_all_historical_ids_and_commits_no_reservation()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        for (var i = 1; i <= 23; i++)
        {
            var attempt = i.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(ErrorCode.PilotAdmissionAttemptReused, (await Assert.ThrowsAsync<DomainException>(() =>
                ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), attempt, evidence, Token))).Error);
        }

        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.False(await context.NativePilotAdmissions.AnyAsync(a => a.ProposalId == proposal.Id, Token));
    }

    [Theory]
    [InlineData("admissionSha256")]
    [InlineData("completeEvidenceSha256")]
    [InlineData("candidateSha256")]
    [InlineData("assetCount")]
    public async Task Native_admission_rejects_transport_substitution(string field)
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        evidence.TamperField = field;
        Assert.Equal(ErrorCode.PilotTransportResponseInvalid, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token))).Error);
    }

    [Fact]
    public async Task Native_admission_rejects_conflicting_request_and_foreign_proposal()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var request = HexId.New();
        var attempt = HexId.New();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, request, attempt, evidence, Token);
        Assert.Equal(ErrorCode.IdempotencyConflict, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.PrepareAdmissionAsync(project, proposal.Id, request, HexId.New(), evidence, Token))).Error);
        Assert.Equal(ErrorCode.IdempotencyConflict, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), attempt, evidence, Token))).Error);
        var other = await host.SeedProjectAsync();
        Assert.Equal(ErrorCode.NotFound, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.PrepareAdmissionAsync(other.Id, proposal.Id, HexId.New(), HexId.New(), evidence, Token))).Error);
        Assert.Equal(ErrorCode.NotFound, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.AuthorizeAdmissionClosedAsync(other.Id, admission.Id, "AUTHORIZE PILOT " + admission.ConsentSha256, evidence, Token))).Error);
    }

    [Theory]
    [InlineData("pins")]
    [InlineData("history")]
    [InlineData("lineage")]
    public async Task Native_admission_rechecks_current_bindings_before_authorization(string change)
    {
        var (project, _, lease, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token);
        if (change == "pins")
        {
            evidence.Binding = EvaluationHash("changed pins");
        }
        else if (change == "history")
        {
            evidence.History["jobIoQualification"]!["fixedReceiptSha256"] = EvaluationHash("changed receipt");
            PilotQualificationFixture.Rechain(evidence.History);
        }
        else
        {
            await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ResponseSha256, EvaluationHash("changed lineage")), Token);
        }

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            ledger.AuthorizeAdmissionClosedAsync(project, admission.Id, "AUTHORIZE PILOT " + admission.ConsentSha256, evidence, Token));
        Assert.NotEqual(ErrorCode.EvaluationRuntimeUnqualified, error.Error);
    }

    [Theory]
    [InlineData("review")]
    [InlineData("proposal")]
    [InlineData("restart")]
    public async Task Native_admission_terminal_transitions_preserve_attempt_exclusion(string transition)
    {
        var (project, _, _, review, proposal, ledger, evidence) = await PilotLedgerAsync();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token);
        if (transition == "review")
        {
            await ledger.CancelReviewAsync(project, review.Id, Token);
        }
        else if (transition == "proposal")
        {
            await ledger.RevokeProposalAsync(project, proposal.Id, Token);
        }
        else
        {
            await ledger.RecoverAsync(Token);
        }

        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        var saved = await context.NativePilotAdmissions.SingleAsync(a => a.Id == admission.Id, Token);
        Assert.Equal(transition == "restart" ? NativePilotAdmissionState.Interrupted : NativePilotAdmissionState.Revoked, saved.State);
        Assert.True(await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == admission.AttemptId, Token));
        await Assert.ThrowsAsync<DomainException>(() =>
            ledger.AuthorizeAdmissionClosedAsync(project, admission.Id, "AUTHORIZE PILOT " + admission.ConsentSha256, evidence, Token));
    }

    [Fact]
    public async Task Native_admission_concurrent_global_attempt_reservation_has_one_winner()
    {
        var first = await PilotLedgerAsync();
        var second = await PilotLedgerAsync();
        var attempt = HexId.New();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> Compete(ProjectId project, string proposal, EfNativeEvaluationLedger ledger, PilotLedgerEvidence evidence) =>
            Task.Run(async () =>
            {
                await start.Task;
                try
                {
                    await ledger.PrepareAdmissionAsync(project, proposal, HexId.New(), attempt, evidence, Token);
                    return true;
                }
                catch (DomainException exception) when (exception.Error == ErrorCode.PilotAdmissionAttemptReused)
                {
                    return false;
                }
            }, Token);
        var left = Compete(first.Project, first.Proposal.Id, first.Ledger, first.Evidence);
        var right = Compete(second.Project, second.Proposal.Id, second.Ledger, second.Evidence);
        start.SetResult();
        Assert.Single(await Task.WhenAll(left, right), x => x);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.Equal(1, await context.NativePilotAdmissions.CountAsync(a => a.AttemptId == attempt, Token));
    }

    [Fact]
    public async Task Native_admission_deleted_project_cannot_release_attempt_or_cleanup_fence()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var attempt = HexId.New();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), attempt, evidence, Token);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var context = await factory.CreateDbContextAsync(Token))
        {
            await context.Projects.Where(p => p.Id == project).ExecuteDeleteAsync(Token);
            Assert.False(await context.NativePilotAdmissions.AnyAsync(a => a.Id == admission.Id, Token));
            Assert.True(await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == attempt, Token));
        }

        var other = await PilotLedgerAsync();
        Assert.Equal(ErrorCode.PilotAdmissionAttemptReused, (await Assert.ThrowsAsync<DomainException>(() =>
            other.Ledger.PrepareAdmissionAsync(other.Project, other.Proposal.Id, HexId.New(), attempt, other.Evidence, Token))).Error);
        // Simulate a future native possible-launch obligation directly in the DB, never via a production API.
        await using (var context = await factory.CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 1 WHERE attempt_id = {attempt}", Token);
        }

        try
        {
            await other.Ledger.RecoverAsync(Token);
            var afterRestart = await PilotLedgerAsync();
            Assert.Equal(ErrorCode.PilotNativeCleanupPending, (await Assert.ThrowsAsync<DomainException>(() =>
                afterRestart.Ledger.PrepareAdmissionAsync(afterRestart.Project, afterRestart.Proposal.Id, HexId.New(), HexId.New(), afterRestart.Evidence, Token))).Error);
            await using var context = await factory.CreateDbContextAsync(Token);
            Assert.True((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == attempt, Token)).CleanupPending);
        }
        finally
        {
            // Test fixture cleanup only; no production clearance path exists.
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {attempt}", Token);
        }
    }
}
