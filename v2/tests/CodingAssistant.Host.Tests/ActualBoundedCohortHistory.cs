using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static async Task<JsonElement> ReadBoundedJsonAsync(string path, CancellationToken token)
    {
        PrivateDataDirectory.ValidateFile(path);
        Assert.InRange(new FileInfo(path).Length, 1L, 2097152L);
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token));
        // Reject duplicate keys and retain a detached immutable value.
        _ = CanonicalJson.Canonicalize(document.RootElement);
        return document.RootElement.Clone();
    }

    private static async Task<string> CaptureBoundedHistoryAsync(string workspace, string commit, string repairReport,
        CancellationToken token)
    {
        await RequireReplacementHistoryAsync(workspace, commit, false, token);
        var report = await ReadBoundedJsonAsync(repairReport, token);
        Assert.Equal("8fd550fd21c5585a622a64aa999c10fb39059d2c", Field(report, "commit"));
        Assert.Equal("CompleteStagedSourceOnlyRepair", Field(report, "stage"));
        Assert.Equal("Repair", Field(report, "phase"));
        Assert.True(report.GetProperty("passed").GetBoolean());
        Assert.True(report.GetProperty("repairAuthorized").GetBoolean());
        Assert.True(report.GetProperty("repairAdmitted").GetBoolean());
        Assert.True(report.GetProperty("repairRecheckAdmitted").GetBoolean());
        foreach (var flag in new[] { "generatedSourceExecuted", "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(report.GetProperty(flag).GetBoolean());
        }

        var preview = report.GetProperty("preview").Deserialize<RetainedSuccessorPreview>(CandidatePreparationJson)!;
        Assert.Equal("2f80d580b7cabd2818ed01a2172b6b1cd607e0b0046698e84eeaa2231894ca7e", preview.Digest());
        Assert.Equal(preview.Digest(), Field(report, "previewSha256"));
        Assert.Equal(preview.Confirmation(), Field(report, "confirmation"));
        Assert.Equal(preview.FailedReportSha256, Sha256Hex.Of(await File.ReadAllBytesAsync(FailedRetainedReport, token)).Value);
        Assert.Equal(preview.ExhaustedReportSha256, Sha256Hex.Of(await File.ReadAllBytesAsync(ExhaustedReport, token)).Value);
        var failedReport = await ReadBoundedJsonAsync(FailedRetainedReport, token);
        Assert.Equal(ConsumedRetainedAuthorization, Field(failedReport, "authorizationBindingSha256"));
        Assert.Equal(ConsumedRetainedAuthorization, CanonicalJson.Hash(failedReport.GetProperty("authorization").GetProperty("binding")).Value);
        var repairRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodingAssistant-V8-RetainedRepair");
        var previous = Assert.Single(Directory.EnumerateFiles(repairRoot, "staged-successor.json", SearchOption.AllDirectories)
            .Where(file => Sha256Hex.Of(File.ReadAllBytes(file)).Value == Field(report, "previewReportSha256")));
        var originalPreview = await ReadBoundedJsonAsync(previous, token);
        Assert.Equal("Prepare", Field(originalPreview, "phase"));
        Assert.Equal("AwaitingExactSuccessorAuthorization", Field(originalPreview, "stage"));
        Assert.True(originalPreview.GetProperty("passed").GetBoolean());
        Assert.False(originalPreview.GetProperty("repairAdmitted").GetBoolean());
        Assert.Equal(preview.Digest(), CanonicalJson.Hash(originalPreview.GetProperty("preview")).Value);
        Assert.Equal(preview.Confirmation(), Field(originalPreview, "confirmation"));

        var storage = new SqliteDatabase(CohortHostDirectory(workspace, true));
        storage.ValidateFiles();
        var lockPath = Path.Combine(storage.Directory, NativeOwnerLease.FileName);
        PrivateDataDirectory.ValidateFile(lockPath);
        using var owner = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var connectionString = new SqliteConnectionStringBuilder(storage.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
        await using var connection = new SqliteConnection(connectionString.ToString());
        await connection.OpenAsync(token);
        using var tx = connection.BeginTransaction(deferred: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.UseTransactionAsync(tx, token);
        var target = await ReadRetainedRepairTargetAsync(db, await ReadBoundedJsonAsync(ExhaustedReport, token),
            preview.FailedBinding.Model, preview.FailedBinding.ModelDigest, token, afterRepair: true, repairCount: 2);
        var project = ProjectId.Parse(RetainedRepairProject);
        var failed = await EfRepairCycleStore.CaptureStagedSuccessorAsync(db, project, JobId.Parse(FailedRetainedCycle), token);
        Assert.Equal(preview.Origin, failed.Origin);
        Assert.Equal(preview.FailedBinding.Digest(), failed.Binding.Digest());
        var saved = report.GetProperty("childEvidence").Deserialize<RetainedStagedChildEvidence>(CandidatePreparationJson)!;
        Assert.Equal("ce14c73ae56cf87baff91ee1acebe718", saved.CycleId);
        Assert.Equal("9c7222c2787788bf929166543b903abf", saved.ChildRunId);
        Assert.Equal(saved.CycleId, Field(report, "repairCycleId"));
        Assert.Equal(saved.ChildRunId, Field(report, "childRunId"));
        var child = await CaptureRetainedStagedChildAsync(db, saved.CycleId, saved.ChildRunId, saved.Binding.Digest(),
            target, preview.Origin, token);
        Assert.Equal(CanonicalJson.Hash(saved), CanonicalJson.Hash(child));
        var row = await db.RepairProposals.AsNoTracking().SingleAsync(p => p.ProjectId == project && p.Id == RetainedProposalId, token);
        var proposal = new RepairProposalView(row.Id, row.Snapshot(), row.SnapshotSha256, row.TriageSha256, row.Revision,
            row.CreatedUtc, false, row.Decisions(), []);
        var recheck = report.GetProperty("recheck").Deserialize<RepairRecheckJobView>(CandidatePreparationJson)!;
        Assert.Equal("8f606a6b41df2efab14485a71a5c0b43", recheck.Id);
        Assert.Equal(recheck.Id, Field(report, "recheckId"));
        await RequireRetainedRepairRecheckAsync(db, child.Binding, child.CycleId, child.ChildRunId, child.SourceFiles,
            child.Scope.SourceFingerprint!, proposal, recheck, preview.Reviewer, preview.ReviewerDigest, token);
        await tx.RollbackAsync(token);
        return CanonicalJson.Hash(new
        {
            Failed = failed.Origin,
            PriorBinding = failed.Binding.Digest(),
            Child = child,
            Recheck = recheck,
            Preview = preview.Digest(),
            ReportSha256 = Sha256Hex.Of(await File.ReadAllBytesAsync(repairReport, token)).Value,
            OriginalDisposition,
            OriginalCleanup,
        }).Value;
    }
}
