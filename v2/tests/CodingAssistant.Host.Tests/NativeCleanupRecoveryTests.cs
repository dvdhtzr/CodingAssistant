using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class NativePilotAdmissionTests
{
    private static JsonObject CleanupResponse(NativeDispatchObligation obligation) => new()
    {
        ["schemaVersion"] = 1,
        ["status"] = "PILOT_EXACT_CLEANUP_OBSERVED",
        ["attemptId"] = obligation.AttemptId,
        ["engineId"] = obligation.EngineId,
        ["policySha256"] = obligation.PolicySha256,
        ["containerId"] = EvaluationHash("exact container"),
        ["archiveSha256"] = EvaluationHash("archived journal"),
        ["containerRemoved"] = true,
        ["executionEnabled"] = false,
        ["runtimeQualified"] = false,
        ["generatedArtifactVerified"] = false,
    };

    [Fact]
    public async Task Cleanup_request_is_exact_read_only_and_observation_distinguishes_journal_from_source_archive()
    {
        var (_, _, obligation, _, _) = await SeedDispatchObligationAsync(commit: false);
        var request = NativeCleanupObservationRequest.Create(obligation);
        using var parsed = JsonDocument.Parse(request.Payload);
        Assert.Equal(2, parsed.RootElement.EnumerateObject().Count());
        Assert.Equal("inspect-exact-cleanup", parsed.RootElement.GetProperty("operation").GetString());
        var identity = parsed.RootElement.GetProperty("identity");
        Assert.Equal(6, identity.EnumerateObject().Count());
        Assert.Equal(obligation.AttemptId, identity.GetProperty("attemptId").GetString());
        Assert.Equal(obligation.EngineId, identity.GetProperty("engineId").GetString());
        Assert.Equal(obligation.PolicySha256, identity.GetProperty("policySha256").GetString());
        Assert.Equal(obligation.ImageId, identity.GetProperty("imageId").GetString());
        Assert.Equal(obligation.CandidateSha256, identity.GetProperty("candidateSha256").GetString());
        Assert.Equal(obligation.ArchiveSha256, identity.GetProperty("archiveSha256").GetString());
        var raw = CleanupResponse(obligation).ToJsonString();
        var observed = request.Validate(raw);
        Assert.Equal(obligation.IdentitySha256, observed.IdentitySha256);
        Assert.Equal(EvaluationHash("exact container"), observed.ContainerId);
        Assert.Equal(EvaluationHash("archived journal"), observed.JournalSha256);
        Assert.NotEqual(obligation.ArchiveSha256, observed.JournalSha256);
        Assert.Equal(EvaluationHash(raw), observed.ObservationSha256);
        Assert.False(observed.ExecutionEnabled);
        Assert.False(observed.CleanupConfirmed);
    }

    [Theory]
    [InlineData("schemaVersion")]
    [InlineData("status")]
    [InlineData("attemptId")]
    [InlineData("engineId")]
    [InlineData("policySha256")]
    [InlineData("containerId")]
    [InlineData("archiveSha256")]
    [InlineData("containerRemoved")]
    [InlineData("executionEnabled")]
    [InlineData("runtimeQualified")]
    [InlineData("generatedArtifactVerified")]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("oversize")]
    [InlineData("malformed")]
    public async Task Cleanup_observation_rejects_invalid_or_substituted_wire_response(string field)
    {
        var (_, _, obligation, _, _) = await SeedDispatchObligationAsync(commit: false);
        var request = NativeCleanupObservationRequest.Create(obligation);
        var response = CleanupResponse(obligation);
        string raw;
        switch (field)
        {
            case "containerRemoved":
                response[field] = false;
                break;
            case "executionEnabled":
            case "runtimeQualified":
            case "generatedArtifactVerified":
                response[field] = true;
                break;
            case "schemaVersion":
                response[field] = 2;
                break;
            case "missing":
                response.Remove("containerId");
                break;
            case "duplicate":
            case "oversize":
            case "malformed":
                break;
            default:
                response[field] = "substituted";
                break;
        }

        raw = response.ToJsonString();
        raw = field switch
        {
            "duplicate" => raw[..^1] + ",\"containerRemoved\":true}",
            "oversize" => raw + new string(' ', 4097),
            "malformed" => "{",
            _ => raw,
        };
        Assert.Equal(ErrorCode.PilotNativeCleanupResponseInvalid, (Assert.Throws<DomainException>(() => request.Validate(raw))).Error);
    }

    [Fact]
    public async Task Cleanup_preflight_refuses_live_claim_and_accepts_only_interrupted_exact_obligation()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            using (var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token))
            {
                Assert.Equal(ErrorCode.PilotNativeCleanupNotTerminal, (await Assert.ThrowsAsync<DomainException>(() =>
                    ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token))).Error);
            }

            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            using var recovered = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            var request = await ledger.CaptureCleanupRequestAsync(recovered, obligation.AttemptId, Token);
            Assert.Equal(obligation.IdentitySha256, request.IdentitySha256);
            await ledger.RevalidateCleanupRequestAsync(recovered, request, Token);
            await using var context = await factory.CreateDbContextAsync(Token);
            Assert.True((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
            Assert.False((await context.NativeDispatchObligations.SingleAsync(o => o.AttemptId == obligation.AttemptId, Token)).CleanupConfirmed);
        }
        finally
        {
            await RemoveCleanupFixtureAsync(obligation.AttemptId);
        }
    }

    [Fact]
    public async Task Cleanup_preflight_after_orphan_recovery_rejects_changed_identity_and_keeps_fence()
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
            Assert.Equal(obligation.IdentitySha256, request.IdentitySha256);
            await using var tamper = await factory.CreateDbContextAsync(Token);
            await tamper.NativeDispatchObligations.Where(o => o.AttemptId == obligation.AttemptId)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.EngineId, "changed-engine"), Token);
            await Assert.ThrowsAsync<DomainException>(() => ledger.RevalidateCleanupRequestAsync(lease, request, Token));
            Assert.True((await tamper.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
        }
        finally
        {
            await RemoveCleanupFixtureAsync(obligation.AttemptId);
        }
    }

    [Fact]
    public async Task Cleanup_preflight_rejects_disposed_lease_and_missing_obligation()
    {
        var (_, _, obligation, ledger, _) = await SeedDispatchObligationAsync(commit: false);
        var disposed = await ledger.AcquireNativeOwnerLeaseAsync(Token);
        disposed.Dispose();
        Assert.Equal(ErrorCode.PilotNativeOwnerLeaseUnavailable, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.CaptureCleanupRequestAsync(disposed, obligation.AttemptId, Token))).Error);
        using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
        Assert.Equal(ErrorCode.PilotNativeRecoveryIdentityInvalid, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token))).Error);
    }

    private async Task RemoveCleanupFixtureAsync(string attemptId)
    {
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        await context.NativeDispatchObligations.Where(o => o.AttemptId == attemptId).ExecuteDeleteAsync(Token);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {attemptId}", Token);
    }
}
