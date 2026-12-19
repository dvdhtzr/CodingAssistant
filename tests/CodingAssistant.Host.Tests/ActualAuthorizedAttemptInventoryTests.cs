using System.Text.Json;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

public sealed class ActualAuthorizedAttemptInventoryTests
{
    // Diagnostic only. No TestHost startup, migration, recovery, inference, launch,
    // authorization, cleanup confirmation or changes to the retained database.
    [Fact]
    public async Task Actual_authorized_attempt_has_read_only_recovery_inventory()
    {
        var input = Environment.GetEnvironmentVariable("CA_V8_FAILED_OWNER_REPORT");
        if (string.IsNullOrWhiteSpace(input))
        {
            Assert.Skip("Explicit owner-local failed attempt report required.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var token = TestContext.Current.CancellationToken;
        var report = Path.GetFullPath(input);
        var workspace = Path.GetDirectoryName(report)!;
        var preparation = Path.GetDirectoryName(workspace)!;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-ActualCandidatePreparation");
        Assert.Equal(root, Path.GetDirectoryName(preparation));
        Assert.Equal("private-candidates", Path.GetFileName(workspace));
        Assert.StartsWith("owner-session-", Path.GetFileName(report), StringComparison.Ordinal);
        Assert.EndsWith(".json", report, StringComparison.Ordinal);
        PrivateDataDirectory.ValidateFile(report);
        using var failed = JsonDocument.Parse(await File.ReadAllBytesAsync(report, token));
        var evidence = failed.RootElement;
        Assert.Equal("03916a05bae91b8486f02b3c4fa121abb730f298", evidence.GetProperty("commit").GetString());
        Assert.Equal("positive-successor", evidence.GetProperty("scenario").GetString());
        Assert.Equal("AuthorizedQualificationAttempt", evidence.GetProperty("stage").GetString());
        Assert.Equal("PILOT_TRANSPORT_RESPONSE_INVALID", evidence.GetProperty("failureCode").GetString());
        Assert.True(evidence.GetProperty("actualConsentSupplied").GetBoolean());
        Assert.False(evidence.GetProperty("passed").GetBoolean());
        Assert.Equal(JsonValueKind.Null, evidence.GetProperty("generatedSourceExecuted").ValueKind);
        var planJson = evidence.GetProperty("executionPlan");
        var plan = planJson.Deserialize<NativeQualificationExecutionPlan>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(plan.ExecutionPlanSha256, planJson.GetProperty("executionPlanSha256").GetString());
        var preflight = plan.Preflight;
        Assert.Equal("fc81eb7c429586f9663fd0e8f63a5f94", preflight.AttemptId);
        Assert.Equal(preflight.PlanSha256, planJson.GetProperty("preflight").GetProperty("planSha256").GetString());

        var storage = new SqliteDatabase(Path.Combine(workspace, "host"));
        Assert.True(File.Exists(storage.FilePath));
        storage.ValidateFiles();
        // The existing lock must be present and unowned. Open it read-only without
        // creating, deleting or changing it; hold it throughout the snapshot.
        var lockPath = Path.Combine(storage.Directory, NativeOwnerLease.FileName);
        PrivateDataDirectory.ValidateFile(lockPath);
        using var owner = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var connectionString = new SqliteConnectionStringBuilder(storage.ConnectionString)
        {
            Mode = SqliteOpenMode.ReadOnly,
        };
        await using var connection = new SqliteConnection(connectionString.ToString());
        await connection.OpenAsync(token);
        using var transaction = connection.BeginTransaction(deferred: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.UseTransactionAsync(transaction, token);

        var id = preflight.AttemptId;
        var attempt = await db.NativePilotAttempts.AsNoTracking().SingleAsync(a => a.AttemptId == id, token);
        var obligation = await db.NativeDispatchObligations.AsNoTracking().SingleAsync(o => o.AttemptId == id, token);
        obligation.RequireIntact();
        Assert.Equal(preflight.RecoveryIdentitySha256, obligation.IdentitySha256);
        Assert.Equal(preflight.AdmissionId, obligation.AdmissionId);
        Assert.Equal(preflight.ProposalId, obligation.ProposalId);
        Assert.Equal(preflight.EngineId, obligation.EngineId);
        Assert.Equal(preflight.Identity.ArchiveSha256, obligation.ArchiveSha256);
        var proposal = await db.NativeExecutionProposals.AsNoTracking().SingleAsync(p => p.Id == obligation.ProposalId, token);
        var admission = await db.NativePilotAdmissions.AsNoTracking().SingleAsync(a => a.Id == obligation.AdmissionId, token);
        Assert.Equal(preflight.Identity, proposal.Identity);
        Assert.Equal(id, admission.AttemptId);
        Assert.Equal(proposal.Id, admission.ProposalId);
        Assert.Equal(obligation.DescriptorSha256, Sha256Hex.Of(admission.TransportJson).Value);
        Assert.Equal(preflight.ConsentSha256, admission.ConsentSha256);
        var row = await db.ActivityEvents.AsNoTracking().SingleAsync(e =>
            e.ReferenceType == "NativeQualificationExecution" && e.ReferenceId == id, token);
        var receipt = NativeQualificationExecutionReceipt.Create(plan, row.CreatedUtc);
        Assert.Equal("NativeQualificationExecutionAuthorized", row.Kind);
        Assert.Equal(ActivityActor.HumanOwner, row.Actor);
        Assert.Equal(ActivityOrigin.HostObservation, row.Origin);
        Assert.Equal(preflight.Identity.ProjectId, row.ProjectId.Value);
        Assert.Equal(preflight.Identity.SourceFingerprint, row.SourceSha256);
        Assert.Equal(JsonSerializer.Serialize(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web)), row.PayloadJson);

        var cleanup = await db.NativeCleanupReceipts.AsNoTracking().SingleOrDefaultAsync(r => r.AttemptId == id, token);
        cleanup?.RequireIntact(obligation);
        var pending = await db.NativePilotAttempts.AsNoTracking().CountAsync(a => a.CleanupPending, token);
        var request = NativeCleanupObservationRequest.Create(obligation);
        NativePreviewJob.RequireDispatchAbsent(request);
        NativePreviewJob.RequireRecoveryAbsent(request);
        var journalRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant", "pilot-attempts");
        var active = Path.Combine(journalRoot, "active");
        var archived = Path.Combine(journalRoot, "attempt-" + id);
        Assert.True(Directory.Exists(journalRoot));

        var inventory = new
        {
            classification = "READ_ONLY_AUTHORIZED_ATTEMPT_INVENTORY",
            attemptId = id,
            executionPlanSha256 = plan.ExecutionPlanSha256,
            recoveryIdentitySha256 = obligation.IdentitySha256,
            executionReceiptSha256 = receipt.ReceiptSha256,
            exactAuthorizationReceiptMatched = true,
            attempt.Historical,
            attempt.CleanupPending,
            pendingAttemptCount = pending,
            obligationState = obligation.State.ToString(),
            proposalState = proposal.State.ToString(),
            admissionState = admission.State.ToString(),
            cleanupReceiptPresent = cleanup is not null,
            dispatchJobAbsent = true,
            recoveryJobAbsent = true,
            activeJournalPresent = Path.Exists(active),
            exactArchivePresent = Path.Exists(archived),
            generatedSourceExecuted = (bool?)null,
            cleanupConfirmedByInventory = false,
            executionEnabled = false,
        };
        // Only bounded identity and state metadata, never raw candidate source or consent.
        await transaction.RollbackAsync(token);
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("CA_V8_INVENTORY_REPORT")!);
        Assert.Equal(workspace, Path.GetDirectoryName(output));
        Assert.StartsWith("authorized-attempt-inventory-", Path.GetFileName(output), StringComparison.Ordinal);
        Assert.EndsWith(".json", output, StringComparison.Ordinal);
        await using var destination = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(destination, inventory, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }, token);
    }
}
