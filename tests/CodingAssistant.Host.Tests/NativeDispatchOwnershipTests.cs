using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class NativePilotAdmissionTests
{
    [Fact]
    public async Task Closed_dispatch_cannot_create_a_possible_launch_record()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token);
        var error = await Assert.ThrowsAsync<DomainException>(() => ledger.BeginDispatchClosedAsync(project,
            admission.Id, "AUTHORIZE PILOT " + admission.ConsentSha256, evidence, Token));
        Assert.Equal(ErrorCode.EvaluationRuntimeUnqualified, error.Error);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.False(await context.NativeDispatchObligations.AnyAsync(o => o.AttemptId == admission.AttemptId, Token));
        Assert.False((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == admission.AttemptId, Token)).CleanupPending);
    }

    // Test-only representation of an already committed possible-launch obligation.
    // No authorization, executable grant, process launch or cleanup observation occurs.
    private async Task<(ProjectId Project, NativePilotAdmission Admission, NativeDispatchObligation Obligation,
        EfNativeEvaluationLedger Ledger, PilotLedgerEvidence Evidence)> SeedDispatchObligationAsync(bool commit = true)
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token);
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        using var lease = NativeOwnerLease.AcquireFor(context);
        var obligation = NativeDispatchObligation.Capture(admission, proposal,
            JsonSerializer.SerializeToElement(evidence.History), DateTimeOffset.UtcNow);
        if (commit)
        {
            await ledger.CommitPossibleLaunchAsync(lease, obligation, evidence, Token);
        }
        else
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Token);
            await ledger.PersistPossibleLaunchAsync(context, lease, obligation, evidence, Token);
            await transaction.RollbackAsync(Token);
        }
        return (project, admission, obligation, ledger, evidence);
    }

    [Fact]
    public async Task Dispatch_obligation_retains_exact_recovery_identity_after_project_deletion_and_restart()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await using (var context = await factory.CreateDbContextAsync(Token))
            {
                await context.Projects.Where(p => p.Id == project).ExecuteDeleteAsync(Token);
                Assert.False(await context.NativePilotAdmissions.AnyAsync(a => a.Id == admission.Id, Token));
            }

            await ledger.RecoverAsync(Token);
            await ledger.RecoverAsync(Token);
            await using var check = await factory.CreateDbContextAsync(Token);
            var saved = await check.NativeDispatchObligations.SingleAsync(o => o.AttemptId == admission.AttemptId, Token);
            Assert.Equal(NativeDispatchObligationState.Interrupted, saved.State);
            Assert.Equal(obligation.IdentitySha256, saved.IdentitySha256);
            Assert.Equal(obligation.JobName, saved.JobName);
            Assert.Equal(@"Local\CodingAssistant-Pilot-" + admission.AttemptId, saved.JobName);
            Assert.Equal(admission.ConsentSha256, saved.ConsentSha256);
            Assert.Equal(admission.TransportSha256, saved.TransportSha256);
            Assert.Equal(admission.DescriptorSha256, saved.DescriptorSha256);
            saved.RequireIntact();
            Assert.False(saved.ExecutionEnabled);
            Assert.False(saved.CleanupConfirmed);
            Assert.True((await check.NativePilotAttempts.SingleAsync(a => a.AttemptId == admission.AttemptId, Token)).CleanupPending);
            Assert.Contains(await ledger.ReadPendingDispatchObligationsAsync(Token), o => o.IdentitySha256 == saved.IdentitySha256);
            var other = await PilotLedgerAsync();
            Assert.Equal(ErrorCode.PilotNativeCleanupPending, (await Assert.ThrowsAsync<DomainException>(() =>
                other.Ledger.PrepareAdmissionAsync(other.Project, other.Proposal.Id, HexId.New(), HexId.New(),
                    other.Evidence, Token))).Error);
        }
        finally
        {
            // Test fixture disposal only. There is no production deletion or clearance method.
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.NativeDispatchObligations.Where(o => o.AttemptId == obligation.AttemptId).ExecuteDeleteAsync(Token);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {obligation.AttemptId}", Token);
        }
    }

    [Fact]
    public async Task Dispatch_obligation_capture_rejects_non_proposed_state()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        // Move the proposal to Revoked without going through the domain flow so the
        // obligation state stays at PossibleLaunch and we isolate the proposal-state guard.
        await context.NativeExecutionProposals
            .Where(p => p.Id == proposal.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.State, NativeEvaluationProposalState.Revoked), Token);
        var revoked = await context.NativeExecutionProposals.SingleAsync(p => p.Id == proposal.Id, Token);
        Assert.Equal(ErrorCode.PilotAdmissionNotCurrent, Assert.Throws<DomainException>(() =>
            NativeDispatchObligation.Capture(admission, revoked,
                JsonSerializer.SerializeToElement(evidence.History), DateTimeOffset.UtcNow)).Error);
    }

    [Fact]
    public async Task Dispatch_obligation_schema_rejects_duplicate_claim_and_cleanup_state()
    {
        var (_, _, obligation, _, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
                context.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE native_dispatch_obligations SET state = 'CleanupConfirmed' WHERE attempt_id = {obligation.AttemptId}", Token));
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
                context.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE native_dispatch_obligations SET job_name = 'foreign' WHERE attempt_id = {obligation.AttemptId}", Token));
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
                context.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM native_pilot_attempts WHERE attempt_id = {obligation.AttemptId}", Token));
            await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
                context.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO native_dispatch_obligations SELECT * FROM native_dispatch_obligations WHERE attempt_id = {obligation.AttemptId}", Token));
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.NativeDispatchObligations.Where(o => o.AttemptId == obligation.AttemptId).ExecuteDeleteAsync(Token);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {obligation.AttemptId}", Token);
        }
    }

    [Theory]
    [InlineData("engine")]
    [InlineData("policy")]
    [InlineData("archive")]
    [InlineData("consent")]
    public async Task Dispatch_recovery_rejects_tampered_persisted_identity(string field)
    {
        var (_, _, obligation, _, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            var hash = EvaluationHash("replacement");
            var rows = context.NativeDispatchObligations.Where(o => o.AttemptId == obligation.AttemptId);
            _ = field switch
            {
                "engine" => await rows.ExecuteUpdateAsync(s => s.SetProperty(o => o.EngineId, "other-engine"), Token),
                "policy" => await rows.ExecuteUpdateAsync(s => s.SetProperty(o => o.PolicySha256, hash), Token),
                "archive" => await rows.ExecuteUpdateAsync(s => s.SetProperty(o => o.ArchiveSha256, hash), Token),
                _ => await rows.ExecuteUpdateAsync(s => s.SetProperty(o => o.ConsentSha256, hash), Token),
            };
            var saved = await rows.SingleAsync(Token);
            Assert.Throws<DomainException>(() => saved.RequireIntact());
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.NativeDispatchObligations.Where(o => o.AttemptId == obligation.AttemptId).ExecuteDeleteAsync(Token);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {obligation.AttemptId}", Token);
        }
    }

    [Fact]
    public async Task Dispatch_possible_launch_and_cleanup_fence_roll_back_together()
    {
        var (_, admission, obligation, ledger, evidence) = await SeedDispatchObligationAsync(commit: false);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        Assert.False(await context.NativeDispatchObligations.AnyAsync(o => o.AttemptId == obligation.AttemptId, Token));
        Assert.False((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == admission.AttemptId, Token)).CleanupPending);
        using var lease = NativeOwnerLease.AcquireFor(context);
        Assert.Equal(ErrorCode.PilotNativeRecoveryIdentityInvalid, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.PersistPossibleLaunchAsync(context, lease, obligation, evidence, Token))).Error);
        Assert.Equal(ErrorCode.PilotNativeRecoveryIdentityInvalid, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.VerifyCommittedPossibleLaunchAsync(lease, obligation, Token))).Error);
    }

    [Fact]
    public async Task Dispatch_revocation_interrupts_but_never_clears_possible_launch()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            await using var context = await factory.CreateDbContextAsync(Token);
            var saved = await context.NativeDispatchObligations.SingleAsync(o => o.AttemptId == obligation.AttemptId, Token);
            Assert.Equal(NativeDispatchObligationState.Interrupted, saved.State);
            Assert.Equal(obligation.IdentitySha256, saved.IdentitySha256);
            Assert.True((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
            Assert.False(saved.CleanupConfirmed);
            Assert.Equal(NativePilotAdmissionState.Revoked,
                (await context.NativePilotAdmissions.SingleAsync(a => a.Id == admission.Id, Token)).State);
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.NativeDispatchObligations.Where(o => o.AttemptId == obligation.AttemptId).ExecuteDeleteAsync(Token);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {obligation.AttemptId}", Token);
        }
    }

    [Fact]
    public async Task Dispatch_obligation_rejects_rechained_historical_substitution()
    {
        var (project, _, _, _, proposal, ledger, evidence) = await PilotLedgerAsync();
        var admission = await ledger.PrepareAdmissionAsync(project, proposal.Id, HexId.New(), HexId.New(), evidence, Token);
        var changed = (JsonObject)evidence.History.DeepClone();
        changed["jobIoQualification"]!["fixedReceiptSha256"] = EvaluationHash("different fixed receipt");
        PilotQualificationFixture.Rechain(changed);
        Assert.Throws<DomainException>(() => NativeDispatchObligation.Capture(admission, proposal,
            JsonSerializer.SerializeToElement(changed), DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Dispatch_obligation_fences_reservations_even_if_attempt_marker_is_missing()
    {
        var (_, _, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await using (var context = await factory.CreateDbContextAsync(Token))
            {
                // Simulate a damaged flag. The independent row must itself remain a fence.
                await context.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {obligation.AttemptId}", Token);
            }

            await ledger.RecoverAsync(Token);
            var other = await PilotLedgerAsync();
            Assert.Equal(ErrorCode.PilotNativeCleanupPending, (await Assert.ThrowsAsync<DomainException>(() =>
                other.Ledger.PrepareAdmissionAsync(other.Project, other.Proposal.Id, HexId.New(), HexId.New(),
                    other.Evidence, Token))).Error);
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.NativeDispatchObligations.Where(o => o.AttemptId == obligation.AttemptId).ExecuteDeleteAsync(Token);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {obligation.AttemptId}", Token);
        }
    }

    [Fact]
    public async Task Concurrent_possible_launch_claims_have_one_durable_owner()
    {
        var (_, _, first, firstLedger, firstEvidence) = await SeedDispatchObligationAsync(commit: false);
        var (_, _, second, secondLedger, secondEvidence) = await SeedDispatchObligationAsync(commit: false);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> Compete(NativeDispatchObligation obligation, EfNativeEvaluationLedger ledger, PilotLedgerEvidence evidence) => Task.Run(async () =>
        {
            await start.Task;
            await using var context = await factory.CreateDbContextAsync(Token);
            try
            {
                using var lease = NativeOwnerLease.AcquireFor(context);
                await using var transaction = await context.Database.BeginTransactionAsync(Token);
                await ledger.PersistPossibleLaunchAsync(context, lease, obligation, evidence, Token);
                await transaction.CommitAsync(Token);
                return true;
            }
            catch (DomainException exception) when (exception.Error == ErrorCode.PilotNativeCleanupPending ||
                exception.Error == ErrorCode.PilotNativeOwnerLeaseUnavailable)
            {
                return false;
            }
        }, Token);
        var left = Compete(first, firstLedger, firstEvidence);
        var right = Compete(second, secondLedger, secondEvidence);
        start.SetResult();
        try
        {
            Assert.Single(await Task.WhenAll(left, right), result => result);
            await using var context = await factory.CreateDbContextAsync(Token);
            Assert.Equal(1, await context.NativeDispatchObligations.CountAsync(o =>
                o.AttemptId == first.AttemptId || o.AttemptId == second.AttemptId, Token));
            Assert.Equal(1, await context.NativePilotAttempts.CountAsync(a => a.CleanupPending &&
                (a.AttemptId == first.AttemptId || a.AttemptId == second.AttemptId), Token));
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.NativeDispatchObligations.Where(o => o.AttemptId == first.AttemptId ||
                o.AttemptId == second.AttemptId).ExecuteDeleteAsync(Token);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {first.AttemptId} OR attempt_id = {second.AttemptId}", Token);
        }
    }

    [Fact]
    public async Task Native_recovery_refuses_live_owner_and_retains_obligation_after_release()
    {
        var (_, _, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            using (var lease = NativeOwnerLease.AcquireFor(context))
            {
                Assert.Equal(ErrorCode.PilotNativeOwnerLeaseUnavailable, (await Assert.ThrowsAsync<DomainException>(() =>
                    ledger.RecoverAsync(Token))).Error);
                await ledger.VerifyCommittedPossibleLaunchAsync(lease, obligation, Token);
            }

            await ledger.RecoverAsync(Token);
            using var recovered = NativeOwnerLease.AcquireFor(context);
            Assert.Equal(ErrorCode.PilotNativeRecoveryIdentityInvalid, (await Assert.ThrowsAsync<DomainException>(() =>
                ledger.VerifyCommittedPossibleLaunchAsync(recovered, obligation, Token))).Error);
            var saved = await context.NativeDispatchObligations.AsNoTracking().SingleAsync(o => o.AttemptId == obligation.AttemptId, Token);
            Assert.Equal(NativeDispatchObligationState.Interrupted, saved.State);
            Assert.False(saved.CleanupConfirmed);
        }
        finally
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            await context.NativeDispatchObligations.Where(o => o.AttemptId == obligation.AttemptId).ExecuteDeleteAsync(Token);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {obligation.AttemptId}", Token);
        }
    }

    [Fact]
    public async Task Native_claim_rejects_fresh_evidence_substitution_under_lease()
    {
        var (_, _, obligation, ledger, evidence) = await SeedDispatchObligationAsync(commit: false);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        using var lease = NativeOwnerLease.AcquireFor(context);
        await using var transaction = await context.Database.BeginTransactionAsync(Token);
        evidence.Snapshot = evidence.Snapshot with { ScopeJson = evidence.Snapshot.ScopeJson + " " };
        await Assert.ThrowsAsync<DomainException>(() =>
            ledger.PersistPossibleLaunchAsync(context, lease, obligation, evidence, Token));
        Assert.False(await context.NativeDispatchObligations.AnyAsync(o => o.AttemptId == obligation.AttemptId, Token));
        Assert.False((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
    }

    [Fact]
    public async Task Disposed_owner_lease_cannot_commit_possible_launch()
    {
        var (_, _, obligation, ledger, evidence) = await SeedDispatchObligationAsync(commit: false);
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        var lease = NativeOwnerLease.AcquireFor(context);
        lease.Dispose();
        Assert.Equal(ErrorCode.PilotNativeOwnerLeaseUnavailable, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.CommitPossibleLaunchAsync(lease, obligation, evidence, Token))).Error);
        Assert.False(await context.NativeDispatchObligations.AnyAsync(o => o.AttemptId == obligation.AttemptId, Token));
        Assert.False((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
    }
}
