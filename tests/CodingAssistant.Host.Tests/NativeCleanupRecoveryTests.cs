using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32.SafeHandles;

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

    [Fact]
    public async Task Cleanup_preflight_rejects_possible_launch_when_no_live_admission_or_proposal_remains()
    {
        var (_, admission, obligation, ledger, _) = await SeedDispatchObligationAsync();
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        try
        {
            await using var context = await factory.CreateDbContextAsync(Token);
            // Set CleanupPending so the follow-on identity check passes on its own.
            await context.NativePilotAttempts
                .Where(a => a.AttemptId == admission.AttemptId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.CleanupPending, true), Token);
            // Remove the admission and proposal so guard #2 (admission state) and #3
            // (proposal state) cannot fire, leaving only guard #1 (obligation state) to
            // prevent cleanup recovery of a still-possible-launch obligation.
            await context.NativePilotAdmissions.Where(a => a.Id == admission.Id).ExecuteDeleteAsync(Token);
            await context.NativeExecutionProposals.Where(p => p.Id == obligation.ProposalId).ExecuteDeleteAsync(Token);
            using var lease = await ledger.AcquireNativeOwnerLeaseAsync(Token);
            Assert.Equal(ErrorCode.PilotNativeCleanupNotTerminal, (await Assert.ThrowsAsync<DomainException>(() =>
                ledger.CaptureCleanupRequestAsync(lease, obligation.AttemptId, Token))).Error);
        }
        finally
        {
            await RemoveCleanupFixtureAsync(obligation.AttemptId);
        }
    }

    private async Task RemoveCleanupFixtureAsync(string attemptId)
    {
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await factory.CreateDbContextAsync(Token);
        await context.NativeDispatchObligations.Where(o => o.AttemptId == attemptId).ExecuteDeleteAsync(Token);
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE native_pilot_attempts SET cleanup_pending = 0 WHERE attempt_id = {attemptId}", Token);
    }

    private sealed class CleanupPinFixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ca-v2-cleanup-");
        internal Dictionary<string, string> Modules { get; } = new(StringComparer.Ordinal);

        internal CleanupPinFixture()
        {
            foreach (var relative in NativeCleanupObservationPins.RequiredFiles)
            {
                Modules.Add(relative, Write(relative, relative));
            }

            Write("node.exe", "node.exe");
            Write("docker.exe", "docker.exe");
        }

        internal string Write(string relative, string value)
        {
            var path = Path.Combine(_root.FullName, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, value, new System.Text.UTF8Encoding(false));
            return EvaluationHash(value);
        }

        internal NativeCleanupObservationPins Prepare(string? node = null, string? nodeHash = null) =>
            NativeCleanupObservationPins.Prepare(_root.FullName, node ?? Path.Combine(_root.FullName, "node.exe"),
                nodeHash ?? EvaluationHash("node.exe"), Path.Combine(_root.FullName, "docker.exe"),
                EvaluationHash("docker.exe"), Modules);

        public void Dispose() => _root.Delete(true);
    }

    [Theory]
    [InlineData("missing-bridge")]
    [InlineData("missing-adapter")]
    [InlineData("extra-active-bridge")]
    public void Cleanup_pins_require_exact_read_only_closure(string change)
    {
        using var fixture = new CleanupPinFixture();
        switch (change)
        {
            case "missing-bridge":
                fixture.Modules.Remove(NativeCleanupObservationRequest.ScriptPath);
                break;
            case "missing-adapter":
                fixture.Modules.Remove(NativeCleanupObservationPins.AdapterPath);
                break;
            default:
                fixture.Modules.Add("tools/m4/native_active_recovery_bridge.mjs", EvaluationHash("active"));
                break;
        }

        Assert.Equal(ErrorCode.PilotHostFilePinsRequired, (Assert.Throws<DomainException>(() => fixture.Prepare())).Error);
    }

    [Fact]
    public void Cleanup_pins_snapshot_owner_configuration_and_reject_changed_bridge_bytes()
    {
        using var fixture = new CleanupPinFixture();
        var prepared = fixture.Prepare();
        fixture.Modules[NativeCleanupObservationRequest.ScriptPath] = EvaluationHash("replacement");
        prepared.VerifyFiles();
        fixture.Write(NativeCleanupObservationRequest.ScriptPath, "replacement");
        Assert.Throws<DomainException>(prepared.VerifyFiles);
    }

    [Fact]
    public void Cleanup_environment_rejects_redirected_local_root_and_replaces_legacy_docker_pins()
    {
        var local = Path.GetTempPath();
        var inherited = new Dictionary<string, string?>
        {
            ["LOCALAPPDATA"] = local,
            ["CA_PILOT_DOCKER_EXE"] = "forged",
            ["CA_PILOT_DOCKER_SHA256"] = "forged",
            ["API_KEY"] = "secret",
        };
        var block = PilotPreviewEnvironment.BuildCleanup(inherited, "node-pin", "docker-path", "docker-pin", local);
        var entries = block.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("CA_PILOT_DOCKER_EXE=docker-path", entries);
        Assert.Contains("CA_PILOT_DOCKER_SHA256=docker-pin", entries);
        Assert.DoesNotContain(entries, e => e.Contains("forged", StringComparison.Ordinal) || e.Contains("secret", StringComparison.Ordinal));
        inherited["LOCALAPPDATA"] = Path.Combine(local, "different");
        Assert.Throws<DomainException>(() =>
            PilotPreviewEnvironment.BuildCleanup(inherited, "node-pin", "docker-path", "docker-pin", local));
    }

    // A test-only empty Windows job: the production observer must neither open it as
    // owner nor consider an empty existing dispatch job equivalent to name absence.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string name);

    [Fact]
    public async Task Native_cleanup_requires_dispatch_job_name_absence_even_for_empty_existing_job()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows dispatch job absence control requires Windows.");
        }

        var (_, _, obligation, _, _) = await SeedDispatchObligationAsync(commit: false);
        var request = NativeCleanupObservationRequest.Create(obligation);
        NativePreviewJob.RequireDispatchAbsent(request);
        using (var existing = CreateJobObjectW(IntPtr.Zero, request.JobName))
        {
            Assert.False(existing.IsInvalid);
            Assert.Equal(ErrorCode.PilotJobOwnershipUnconfirmed,
                (Assert.Throws<DomainException>(() => NativePreviewJob.RequireDispatchAbsent(request))).Error);
        }

        NativePreviewJob.RequireDispatchAbsent(request);
    }

    [Theory]
    [InlineData("success")]
    [InlineData("overflow")]
    public async Task Owner_native_cleanup_transport_fixed_control_is_bounded_and_never_attests(string control)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows native cleanup transport control requires Windows.");
        }

        var node = Environment.GetEnvironmentVariable("CA_V2_NATIVE_TEST_NODE");
        var nodeHash = Environment.GetEnvironmentVariable("CA_V2_NATIVE_TEST_NODE_SHA256");
        if (string.IsNullOrEmpty(node) || string.IsNullOrEmpty(nodeHash))
        {
            Assert.Skip("Set explicit owner-local Node path and SHA256 to run native cleanup transport controls.");
        }

        var (_, _, obligation, _, _) = await SeedDispatchObligationAsync(commit: false);
        var request = NativeCleanupObservationRequest.Create(obligation);
        using var fixture = new CleanupPinFixture();
        var response = CleanupResponse(obligation).ToJsonString();
        var output = control == "success"
            ? "process.stdout.write(" + JsonSerializer.Serialize(response) + ");"
            : "process.stdout.write('x'.repeat(4097));";
        // Only the test assembly creates this harmless fixed script in a temp closure.
        var script = "import fs from 'node:fs'; const input=fs.readFileSync(0,'utf8'); " +
            "if(input!==" + JsonSerializer.Serialize(request.Payload) +
            " || process.env.CA_PILOT_DOCKER_SHA256!==" + JsonSerializer.Serialize(EvaluationHash("docker.exe")) +
            ") process.exit(2); " + output;
        fixture.Modules[NativeCleanupObservationRequest.ScriptPath] = fixture.Write(NativeCleanupObservationRequest.ScriptPath, script);
        var pins = fixture.Prepare(node!, nodeHash!);
        if (control == "success")
        {
            var observed = await NativePreviewJob.ObserveCleanupAsync(request, pins, Token);
            Assert.Equal(EvaluationHash(response), observed.ObservationSha256);
            Assert.False(observed.CleanupConfirmed);
        }
        else
        {
            await Assert.ThrowsAsync<DomainException>(() => NativePreviewJob.ObserveCleanupAsync(request, pins, Token));
        }
    }
}
