using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class NativePilotAdmissionTests
{
    [Fact]
    public async Task Active_cleanup_request_changes_only_operation_and_has_distinct_job_identity()
    {
        var (_, _, obligation, _, _) = await SeedDispatchObligationAsync(commit: false);
        var observation = NativeCleanupObservationRequest.Create(obligation);
        var active = NativeActiveCleanupRequest.Create(observation);
        using var readOnly = JsonDocument.Parse(observation.Payload);
        using var recovery = JsonDocument.Parse(active.Payload);
        Assert.Equal(2, recovery.RootElement.EnumerateObject().Count());
        Assert.Equal("recover-exact-cleanup", recovery.RootElement.GetProperty("operation").GetString());
        Assert.Equal(readOnly.RootElement.GetProperty("identity").GetRawText(),
            recovery.RootElement.GetProperty("identity").GetRawText());
        Assert.Equal(@"Local\CodingAssistant-PilotRecovery-" + obligation.AttemptId, active.JobName);
        Assert.NotEqual(obligation.JobName, active.JobName);
        Assert.False(NativePreviewJob.IsName(active.JobName));
        Assert.Equal(active.JobName, NativeActiveCleanupRequest.Create(observation).JobName);
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("container")]
    [InlineData("journal")]
    public async Task Active_cleanup_requires_agreement_with_separate_independent_observation(string field)
    {
        var (_, _, obligation, _, _) = await SeedDispatchObligationAsync(commit: false);
        var request = NativeCleanupObservationRequest.Create(obligation);
        var raw = CleanupResponse(obligation).ToJsonString();
        var outcome = NativeActiveCleanupRequest.Create(request).Validate(raw);
        var observation = request.Validate(raw);
        outcome.RequireIndependentAgreement(observation);
        var mismatch = field switch
        {
            "identity" => observation with { IdentitySha256 = EvaluationHash("different identity") },
            "container" => observation with { ContainerId = EvaluationHash("different container") },
            _ => observation with { JournalSha256 = EvaluationHash("different journal") },
        };
        Assert.Equal(ErrorCode.PilotNativeCleanupResponseInvalid,
            Assert.Throws<DomainException>(() => outcome.RequireIndependentAgreement(mismatch)).Error);
        Assert.False(observation.CleanupConfirmed);
    }

    [Fact]
    public void Active_cleanup_requires_separate_pin_and_rechecks_shared_observer()
    {
        using var fixture = new CleanupPinFixture();
        var observer = fixture.Prepare();
        Assert.Throws<DomainException>(() => NativeActiveCleanupPins.Prepare(observer, EvaluationHash("missing")));
        var hash = fixture.Write(NativeActiveCleanupRequest.ScriptPath, "active bridge");
        var pins = NativeActiveCleanupPins.Prepare(observer, hash);
        Assert.Same(observer, pins.Observer);
        Assert.NotEqual(observer.BindingSha256, pins.BindingSha256);
        pins.VerifyFiles();
        fixture.Write(NativeActiveCleanupRequest.ScriptPath, "changed");
        Assert.Throws<DomainException>(pins.VerifyFiles);
        observer.VerifyFiles();
        fixture.Write(NativeActiveCleanupRequest.ScriptPath, "active bridge");
        fixture.Write(NativeCleanupObservationRequest.ScriptPath, "changed observer");
        Assert.Throws<DomainException>(pins.VerifyFiles);
    }

    [Fact]
    public async Task Active_cleanup_refuses_nonterminal_or_disposed_owner_before_native_io()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        try
        {
            using var fixture = new CleanupPinFixture();
            var pins = NativeActiveCleanupPins.Prepare(fixture.Prepare(),
                fixture.Write(NativeActiveCleanupRequest.ScriptPath, "not executable"));
            var active = NativeActiveCleanupRequest.Create(NativeCleanupObservationRequest.Create(obligation));
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            Assert.Equal(ErrorCode.PilotNativeCleanupNotTerminal, (await Assert.ThrowsAsync<DomainException>(() =>
                NativePreviewJob.RecoverCleanupAsync(ledger, lease, active, pins, Token))).Error);
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            lease.Dispose();
            Assert.Equal(ErrorCode.PilotNativeOwnerLeaseUnavailable, (await Assert.ThrowsAsync<DomainException>(() =>
                NativePreviewJob.RecoverCleanupAsync(ledger, lease, active, pins, Token))).Error);
        }
        finally
        {
            await RemoveCleanupFixtureAsync(obligation.AttemptId);
        }
    }

    [Fact]
    public async Task Active_cleanup_pre_cancelled_request_never_mutates_or_confirms()
    {
        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            var request = NativeActiveCleanupRequest.Create(await ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token));
            using var fixture = new CleanupPinFixture();
            var pins = NativeActiveCleanupPins.Prepare(fixture.Prepare(),
                fixture.Write(NativeActiveCleanupRequest.ScriptPath, "not executable"));
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                NativePreviewJob.RecoverCleanupAsync(ledger, lease, request, pins, cancelled.Token));
            await using var context = await factory.CreateDbContextAsync(Token);
            Assert.False(await context.NativeCleanupReceipts.AnyAsync(r => r.AttemptId == obligation.AttemptId, Token));
            Assert.True((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
        }
        finally
        {
            await RemoveCleanupFixtureAsync(obligation.AttemptId);
        }
    }

    [Fact]
    public async Task Active_cleanup_existing_recovery_job_blocks_observation_and_reentry()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows recovery job absence control requires Windows.");
        }

        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        try
        {
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            var request = await ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token);
            var active = NativeActiveCleanupRequest.Create(request);
            using var fixture = new CleanupPinFixture();
            var pins = NativeActiveCleanupPins.Prepare(fixture.Prepare(),
                fixture.Write(NativeActiveCleanupRequest.ScriptPath, "not executable"));
            NativePreviewJob.RequireRecoveryAbsent(request);
            using (var existing = CreateJobObjectW(IntPtr.Zero, active.JobName))
            {
                Assert.False(existing.IsInvalid);
                Assert.Equal(ErrorCode.PilotJobOwnershipUnconfirmed, (await Assert.ThrowsAsync<DomainException>(() =>
                    NativePreviewJob.RecoverCleanupAsync(ledger, lease, active, pins, Token))).Error);
                Assert.Equal(ErrorCode.PilotJobOwnershipUnconfirmed, (await Assert.ThrowsAsync<DomainException>(() =>
                    NativePreviewJob.ObserveCleanupAsync(request, pins.Observer, Token))).Error);
            }

            NativePreviewJob.RequireRecoveryAbsent(request);
        }
        finally
        {
            await RemoveCleanupFixtureAsync(obligation.AttemptId);
        }
    }

    [Theory]
    [InlineData("success")]
    [InlineData("mismatch")]
    [InlineData("nonzero")]
    [InlineData("overflow")]
    public async Task Active_cleanup_fixed_native_control_never_clears_fence_by_itself(string control)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows active cleanup transport control requires Windows.");
        }

        var node = Environment.GetEnvironmentVariable("CA_V2_NATIVE_TEST_NODE");
        var nodeHash = Environment.GetEnvironmentVariable("CA_V2_NATIVE_TEST_NODE_SHA256");
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(nodeHash))
        {
            Assert.Skip("Set explicit owner-local Node path and SHA256 to run active recovery controls.");
        }

        var (project, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await ledger.RevokeProposalAsync(project, admission.ProposalId, Token);
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            var request = await ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token);
            var active = NativeActiveCleanupRequest.Create(request);
            using var fixture = new CleanupPinFixture();
            var response = CleanupResponse(obligation);
            var readOnlyResponse = response.ToJsonString();
            if (control == "mismatch")
            {
                response["archiveSha256"] = EvaluationHash("different journal");
            }

            static string FixedScript(string payload, string output) =>
                "import fs from 'node:fs'; const input=fs.readFileSync(0,'utf8'); " +
                "if(input!==" + JsonSerializer.Serialize(payload) + ") process.exit(3); " + output;
            fixture.Modules[NativeCleanupObservationRequest.ScriptPath] = fixture.Write(NativeCleanupObservationRequest.ScriptPath,
                FixedScript(request.Payload, "process.stdout.write(" + JsonSerializer.Serialize(readOnlyResponse) + ");"));
            var activeOutput = control switch
            {
                "nonzero" => "process.exit(2);",
                "overflow" => "process.stdout.write('x'.repeat(4097));",
                _ => "process.stdout.write(" + JsonSerializer.Serialize(response.ToJsonString()) + ");",
            };
            var activeHash = fixture.Write(NativeActiveCleanupRequest.ScriptPath, FixedScript(active.Payload, activeOutput));
            var pins = NativeActiveCleanupPins.Prepare(fixture.Prepare(node!, nodeHash!), activeHash);
            if (control is "nonzero" or "overflow")
            {
                await Assert.ThrowsAsync<DomainException>(() => NativePreviewJob.RecoverCleanupAsync(ledger, lease, active, pins, Token));
            }
            else
            {
                var outcome = await NativePreviewJob.RecoverCleanupAsync(ledger, lease, active, pins, Token);
                var observed = await NativePreviewJob.ObserveCleanupAsync(request, pins.Observer, Token);
                if (control == "mismatch")
                {
                    Assert.Throws<DomainException>(() => outcome.RequireIndependentAgreement(observed));
                }
                else
                {
                    outcome.RequireIndependentAgreement(observed);
                }
            }

            await using var context = await factory.CreateDbContextAsync(Token);
            Assert.False(await context.NativeCleanupReceipts.AnyAsync(r => r.AttemptId == obligation.AttemptId, Token));
            Assert.True((await context.NativePilotAttempts.SingleAsync(a => a.AttemptId == obligation.AttemptId, Token)).CleanupPending);
        }
        finally
        {
            await RemoveCleanupFixtureAsync(obligation.AttemptId);
        }
    }
}
