using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class NativePilotAdmissionTests
{
    // These tests validate the storage boundary with synthetic metadata only.
    // They do not attest native cleanup or invoke the production observer.
    private async Task<NativeCleanupReceipt> RecordFixtureConfirmationAsync(EfNativeEvaluationLedger ledger,
        NativeOwnerLease lease, NativeCleanupObservationRequest request, NativeCleanupObservation observation,
        bool commit = true, string? binding = null)
    {
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        await using var transaction = await context.Database.BeginTransactionAsync(Token);
        var receipt = await ledger.PersistCleanupConfirmationAsync(context, lease, request, observation,
            binding ?? EvaluationHash("fixture observer pins"), Token);
        if (commit)
        {
            await transaction.CommitAsync(Token);
        }
        else
        {
            await transaction.RollbackAsync(Token);
        }

        return receipt;
    }

    private async Task RemoveConfirmationFixtureAsync(string attemptId)
    {
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        await context.NativeCleanupReceipts.Where(r => r.AttemptId == attemptId).ExecuteDeleteAsync(Token);
        await RemoveCleanupFixtureAsync(attemptId);
    }

    [Fact]
    public async Task Cleanup_confirmation_and_flag_discharge_commit_together_and_survive_project_deletion()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            using (var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token))
            {
                var request = await ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token);
                var observation = request.Validate(CleanupResponse(obligation).ToJsonString());
                var receipt = await RecordFixtureConfirmationAsync(ledger, lease, request, observation);
                await using var context = await factory.CreateDbContextAsync(Token);
                var saved = await context.NativeCleanupReceipts.SingleAsync(r => r.AttemptId == obligation.AttemptId, Token);
                var retained = await context.NativeDispatchObligations.SingleAsync(o => o.AttemptId == obligation.AttemptId, Token);
                saved.RequireIntact(retained);
                Assert.Equal(receipt.ReceiptSha256, saved.ReceiptSha256);
                Assert.False((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
                Assert.DoesNotContain(await ledger.ReadPendingDispatchObligationsAsync(Token), o => o.AttemptId == obligation.AttemptId);
                await context.Projects.Where(p => p.Id == project).ExecuteDeleteAsync(Token);
            }

            await ledger.RecoverAsync(Token);
            await using var check = await factory.CreateDbContextAsync(Token);
            Assert.True(await check.NativeCleanupReceipts.AnyAsync(r => r.AttemptId == obligation.AttemptId, Token));
            Assert.True(await check.NativeDispatchObligations.AnyAsync(o => o.AttemptId == obligation.AttemptId, Token));
            var other = await PilotLedgerAsync();
            var fresh = await other.Ledger.PrepareAdmissionAsync(other.Project, other.Proposal.Id, HexId.New(), HexId.New(), other.Evidence, Token);
            Assert.NotEqual(obligation.AttemptId, fresh.AttemptId);
            var replay = await PilotLedgerAsync();
            Assert.Equal(ErrorCode.PilotAdmissionAttemptReused, (await Assert.ThrowsAsync<DomainException>(() =>
                replay.Ledger.PrepareAdmissionAsync(replay.Project, replay.Proposal.Id, HexId.New(), obligation.AttemptId,
                    replay.Evidence, Token))).Error);
        }
        finally
        {
            await RemoveConfirmationFixtureAsync(obligation.AttemptId);
        }
    }

    [Fact]
    public async Task Cleanup_confirmation_can_record_an_orphan_without_recreating_project()
    {
        var (project, _, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await using (var context = await factory.CreateDbContextAsync(Token))
            {
                await context.Projects.Where(p => p.Id == project).ExecuteDeleteAsync(Token);
            }

            await ledger.RecoverAsync(Token);
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            var request = await ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token);
            await RecordFixtureConfirmationAsync(ledger, lease, request, request.Validate(CleanupResponse(obligation).ToJsonString()));
            await using var check = await factory.CreateDbContextAsync(Token);
            Assert.False(await check.Projects.AnyAsync(p => p.Id == project, Token));
            Assert.True(await check.NativeCleanupReceipts.AnyAsync(r => r.AttemptId == obligation.AttemptId, Token));
            Assert.False((await check.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
        }
        finally
        {
            await RemoveConfirmationFixtureAsync(obligation.AttemptId);
        }
    }

    [Fact]
    public async Task Cleanup_confirmation_rollback_retains_both_fences()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            var request = await ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token);
            await RecordFixtureConfirmationAsync(ledger, lease, request, request.Validate(CleanupResponse(obligation).ToJsonString()), commit: false);
            await using var check = await factory.CreateDbContextAsync(Token);
            Assert.False(await check.NativeCleanupReceipts.AnyAsync(r => r.AttemptId == obligation.AttemptId, Token));
            Assert.True((await check.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
            Assert.Contains(await ledger.ReadPendingDispatchObligationsAsync(Token), o => o.AttemptId == obligation.AttemptId);
        }
        finally
        {
            await RemoveConfirmationFixtureAsync(obligation.AttemptId);
        }
    }

    [Fact]
    public async Task Cleanup_confirmation_replay_is_exact_and_never_replaces_original_receipt()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        try
        {
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            var request = await ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token);
            var raw = CleanupResponse(obligation);
            var observation = request.Validate(raw.ToJsonString());
            var first = await RecordFixtureConfirmationAsync(ledger, lease, request, observation);
            var replay = await RecordFixtureConfirmationAsync(ledger, lease, request, observation);
            Assert.Equal(first.ReceiptSha256, replay.ReceiptSha256);
            Assert.Equal(first.RecordedUtc, replay.RecordedUtc);
            raw["archiveSha256"] = EvaluationHash("different journal");
            Assert.Equal(ErrorCode.IdempotencyConflict, (await Assert.ThrowsAsync<DomainException>(() =>
                RecordFixtureConfirmationAsync(ledger, lease, request, request.Validate(raw.ToJsonString())))).Error);
            Assert.Equal(ErrorCode.IdempotencyConflict, (await Assert.ThrowsAsync<DomainException>(() =>
                RecordFixtureConfirmationAsync(ledger, lease, request, observation, binding: EvaluationHash("different pins")))).Error);
        }
        finally
        {
            await RemoveConfirmationFixtureAsync(obligation.AttemptId);
        }
    }

    [Theory]
    [InlineData("receipt")]
    [InlineData("journal")]
    [InlineData("observer")]
    [InlineData("missing")]
    public async Task Cleanup_confirmation_damage_never_bypasses_global_fence(string field)
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            var request = await ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token);
            await RecordFixtureConfirmationAsync(ledger, lease, request, request.Validate(CleanupResponse(obligation).ToJsonString()));
            await using var context = await factory.CreateDbContextAsync(Token);
            var rows = context.NativeCleanupReceipts.Where(r => r.AttemptId == obligation.AttemptId);
            var replacement = EvaluationHash("replacement");
            _ = field switch
            {
                "receipt" => await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReceiptSha256, replacement), Token),
                "journal" => await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.JournalSha256, replacement), Token),
                "observer" => await rows.ExecuteUpdateAsync(s => s.SetProperty(r => r.ObserverBindingSha256, replacement), Token),
                _ => await rows.ExecuteDeleteAsync(Token),
            };
            var other = await PilotLedgerAsync();
            await Assert.ThrowsAsync<DomainException>(() => other.Ledger.PrepareAdmissionAsync(other.Project, other.Proposal.Id,
                HexId.New(), HexId.New(), other.Evidence, Token));
        }
        finally
        {
            await RemoveConfirmationFixtureAsync(obligation.AttemptId);
        }
    }

    [Fact]
    public async Task Cleanup_confirmation_rejects_forged_observation_and_nonterminal_attempt()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        try
        {
            var request = NativeCleanupObservationRequest.Create(obligation);
            var observation = request.Validate(CleanupResponse(obligation).ToJsonString());
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            Assert.Equal(ErrorCode.PilotNativeCleanupNotTerminal, (await Assert.ThrowsAsync<DomainException>(() =>
                RecordFixtureConfirmationAsync(ledger, lease, request, observation))).Error);
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            Assert.Equal(ErrorCode.PilotNativeCleanupResponseInvalid, (await Assert.ThrowsAsync<DomainException>(() =>
                RecordFixtureConfirmationAsync(ledger, lease, request, observation with { JournalSha256 = EvaluationHash("forged") }))).Error);
        }
        finally
        {
            await RemoveConfirmationFixtureAsync(obligation.AttemptId);
        }
    }
}
