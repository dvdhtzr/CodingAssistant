using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class NativePilotAdmissionTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string EvaluationHash(string text) => Sha256Hex.Of(text).Value;

    private static string EvaluatorHash => EvaluationHash("synthetic evaluator");

    private sealed class PilotLedgerEvidence(NativeTransportSnapshot snapshot) : INativePilotEvidenceReader
    {
        private readonly NativeTransportSnapshot _original = snapshot;
        private NativeEvaluationIdentity Identity => _original.Identity;
        public NativeTransportSnapshot Snapshot { get; set; } = snapshot;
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
                admissionSha256 = Identity.AdmissionSha256,
                candidateSha256 = Identity.CandidateSha256,
                archiveSha256 = Identity.ArchiveSha256,
                completeEvidenceSha256 = History["dispatchEvidenceSha256"]!.GetValue<string>(),
                policySha256 = build["policySha256"]!.GetValue<string>(),
                adapterSha256 = build["policy"]!["adapterSha256"]!.GetValue<string>(),
                evaluatorSha256 = Identity.EvaluatorSha256,
                engineId = History["engineId"]!.GetValue<string>(),
                sourceFingerprint = Identity.SourceFingerprint,
                assetCount = _original.AssetCount,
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
                JsonSerializer.SerializeToElement(History), transport.ToJsonString(), Snapshot));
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
        var snapshot = await ledger.CaptureTransportAsync(project, proposal.Id, Token);
        return (project, run, lease, review, proposal, ledger, new PilotLedgerEvidence(snapshot));
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("prepared")]
    [InlineData("interrupted")]
    [InlineData("cleanup-pending")]
    [InlineData("historical")]
    [InlineData("claim")]
    [InlineData("foreign")]
    public async Task Successor_predecessor_requires_exact_revoked_unlaunched_reservation(string state)
    {
        var (project, _, _, review, proposal, ledger, evidence) = await PilotLedgerAsync();
        var attempt = HexId.New();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), attempt, evidence, Token);
        if (state == "interrupted")
        {
            await ledger.RecoverAsync(Token);
        }
        else if (state != "prepared")
        {
            await ledger.RevokeProposalAsync(project, proposal.Id, Token);
        }

        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(Token);
        if (state == "cleanup-pending")
        {
            await db.NativePilotAttempts.Where(a => a.AttemptId == attempt)
                .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.CleanupPending, true), Token);
        }
        else if (state == "historical")
        {
            await db.NativePilotAttempts.Where(a => a.AttemptId == attempt)
                .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.Historical, true), Token);
        }
        else if (state == "claim")
        {
            db.ActivityEvents.Add(CodingAssistant.Domain.Activity.ActivityEvent.Create(project,
                "NativeQualificationClaimRehearsed", DateTimeOffset.UtcNow,
                new CodingAssistant.Domain.Activity.ActivityDetails(ReferenceType: "NativeQualificationClaimRehearsal",
                    ReferenceId: attempt)));
            await db.SaveChangesAsync(Token);
        }

        try
        {
            if (state == "revoked")
            {
                var result = await EfNativeEvaluationLedger.ReadPredecessorAsync(db, review.Identity, review.Id, Token);
                Assert.Equal(attempt, result.PredecessorAttemptId);
                Assert.Equal(admission.Id, result.PredecessorAdmissionId);
                Assert.Equal(proposal.Id, result.PredecessorProposalId);
                Assert.Equal(review.IdentitySha256, result.IdentitySha256);
                Assert.NotEqual(review.RequestId, result.Generation);
                Assert.Equal(result, await EfNativeEvaluationLedger.ReadPredecessorAsync(db, review.Identity, review.Id, Token));
            }
            else
            {
                var identity = state == "foreign" ? review.Identity with { ProjectId = HexId.New() } : review.Identity;
                await Assert.ThrowsAsync<DomainException>(() => EfNativeEvaluationLedger.ReadPredecessorAsync(db, identity, review.Id, Token));
            }

            Assert.False(await db.ActivityEvents.AnyAsync(e => e.ReferenceType == "NativeQualificationSuccessor" && e.ProjectId == project, Token));
        }
        finally
        {
            if (state == "cleanup-pending")
            {
                await db.NativePilotAttempts.Where(a => a.AttemptId == attempt)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.CleanupPending, false), Token);
            }

            if (state == "prepared")
            {
                await ledger.RevokeProposalAsync(project, proposal.Id, Token);
            }
        }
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
    public async Task Native_admission_rejects_live_attempt_included_in_history_set()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        // The first fixture history ID.  A prior test may have already written it as
        // Historical = true; upsert it as a live (non-historical) reserved attempt so
        // ExcludeHistoryAsync encounters a !Historical row and must throw.
        // RequireFresh does not fire because the new admission's own attempt ID is fresh.
        var fixtureId = 1.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);
        await using var setup = await factory.CreateDbContextAsync(Token);
        await setup.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO native_pilot_attempts (attempt_id, historical, cleanup_pending) VALUES ({fixtureId}, 0, 0) ON CONFLICT(attempt_id) DO UPDATE SET historical = 0", Token);
        try
        {
            Assert.Equal(ErrorCode.PilotAdmissionAttemptReused, (await Assert.ThrowsAsync<DomainException>(() =>
                ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token))).Error);
        }
        finally
        {
            await setup.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET historical = 1 WHERE attempt_id = {fixtureId}", Token);
        }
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

    [Fact]
    public async Task Historical_attempt_exclusion_survives_new_receipt_selection()
    {
        var first = await PilotLedgerAsync();
        await first.Ledger.PrepareAdmissionAsync(first.Project, first.Proposal.Id, HexId.New(), HexId.New(), first.Evidence, Token);
        var second = await PilotLedgerAsync();
        var replaced = second.Evidence.History["jobIoQualification"]!["attempts"]!["crash"]!["attemptId"]!.GetValue<string>();
        second.Evidence.History["jobIoQualification"]!["attempts"]!["crash"]!["attemptId"] = HexId.New();
        PilotQualificationFixture.Rechain(second.Evidence.History);
        Assert.Equal(ErrorCode.PilotAdmissionAttemptReused, (await Assert.ThrowsAsync<DomainException>(() =>
            second.Ledger.PrepareAdmissionAsync(second.Project, second.Proposal.Id, HexId.New(), replaced, second.Evidence, Token))).Error);
    }

    [Fact]
    public async Task Admission_and_attempt_reservation_roll_back_together_on_database_failure()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var attempt = HexId.New();
        var historical = HexId.New();
        evidence.History["jobIoQualification"]!["attempts"]!["crash"]!["attemptId"] = historical;
        PilotQualificationFixture.Rechain(evidence.History);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var context = await factory.CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_pilot_admission BEFORE INSERT ON native_pilot_admissions " +
                "BEGIN SELECT RAISE(ABORT, 'test rollback'); END;", Token);
        }

        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), attempt, evidence, Token));
            await using var context = await factory.CreateDbContextAsync(Token);
            Assert.False(await context.NativePilotAdmissions.AnyAsync(a => a.ProposalId == proposal.Id, Token));
            Assert.False(await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == attempt || a.AttemptId == historical, Token));
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_pilot_admission;", Token);
        }
    }

    [Fact]
    public async Task Admission_schema_forbids_authorized_state_and_tampered_descriptor_cannot_be_used()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var request = HexId.New();
        var attempt = HexId.New();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, request, attempt, evidence, Token);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_admissions SET state = 'Authorized' WHERE id = {admission.Id}", Token));
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 1 WHERE historical = 1", Token));
            var saved = await context.NativePilotAdmissions.SingleAsync(a => a.Id == admission.Id, Token);
            Assert.Equal(admission.TransportJson, saved.TransportJson);
            Assert.Equal(admission.HistoricalEvidenceSha256, saved.HistoricalEvidenceSha256);
            Assert.Equal(admission.HistoricalBindingSha256, saved.HistoricalBindingSha256);
            var changed = saved.TransportJson + " ";
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_admissions SET transport_json = {changed} WHERE id = {admission.Id}", Token);
        }

        Assert.Equal(ErrorCode.PilotAdmissionNotCurrent, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.AuthorizeAdmissionClosedAsync(project, admission.Id, "AUTHORIZE PILOT " + admission.ConsentSha256, evidence, Token))).Error);
        Assert.Equal(ErrorCode.IdempotencyConflict, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.PrepareAdmissionAsync(project, proposal.Id, request, attempt, evidence, Token))).Error);
    }

    [Fact]
    public async Task Unresolved_smoke_cleanup_blocks_new_pilot_reservation()
    {
        var (project, run, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var hash = EvaluationHash("smoke fixture");
        var scope = new SourceSmokeScopeBinding(project, run, proposal.Identity.PlanSha256, hash, hash, hash, hash, 1);
        var consent = new SourceSmokeAdmission(HexId.New(), hash, hash, true, new SourceSmokePins("sha256:" + hash, hash, hash, 1));
        var receipt = SourceSmokeReceipt.Reserve(scope, consent, DateTimeOffset.UtcNow);
        await using (var context = await factory.CreateDbContextAsync(Token))
        {
            context.SourceSmokeReceipts.Add(receipt);
            await context.SaveChangesAsync(Token);
        }

        try
        {
            Assert.Equal(ErrorCode.PilotNativeCleanupPending, (await Assert.ThrowsAsync<DomainException>(() =>
                ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token))).Error);
        }
        finally
        {
            // Schema-only fixture never launched anything.
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.SourceSmokeReceipts.Where(r => r.Id == receipt.Id).ExecuteDeleteAsync(Token);
        }
    }

    [Theory]
    [InlineData("scope")]
    [InlineData("criteria")]
    [InlineData("contract")]
    [InlineData("qualification")]
    [InlineData("archive")]
    [InlineData("authorization")]
    public async Task Native_admission_requires_exact_transport_snapshot_inside_reservation_transaction(string field)
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var original = evidence.Snapshot;
        evidence.Snapshot = field switch
        {
            "scope" => original with { ScopeJson = original.ScopeJson + " " },
            "criteria" => original with { CriteriaJson = original.CriteriaJson + " " },
            "contract" => original with { ContractJson = original.ContractJson + " " },
            "qualification" => original with { QualificationJson = original.QualificationJson + " " },
            "archive" => original with { ArchiveBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }) },
            _ => original with { AuthorizationSha256 = EvaluationHash("substituted proposal authority") },
        };
        var attempt = HexId.New();
        Assert.Equal(ErrorCode.PilotAdmissionNotCurrent, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), attempt, evidence, Token))).Error);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.False(await context.NativePilotAttempts.AnyAsync(a => a.AttemptId == attempt, Token));
        Assert.False(await context.NativePilotAdmissions.AnyAsync(a => a.ProposalId == proposal.Id, Token));
    }
}
