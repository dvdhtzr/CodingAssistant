using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string ReplacementCohort = "actual-calculation-journal-replacement-v1";
    private const string OriginalDisposition = "537c994d80af13a0f11b680afee3f02111e502c6bd2abed542618808e08be7a7";
    private const string OriginalCleanup = "dc4c6c02bb3c03f1f27502067a47d790ba7b4f2da08bc63574391f0be606e262";
    private const string OriginalAttempt = "f450d9a7aaf6135636dce40facc7dcf8";
    private const string InterruptedAttempt = "fc81eb7c429586f9663fd0e8f63a5f94";

    private static bool IsReplacementCohort => Environment.GetEnvironmentVariable("CA_V8_REPLACEMENT_COHORT") == "1";

    private static string OriginalWorkspace => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodingAssistant-V8-ActualCandidatePreparation", "31dca3efe643-70a416d1c10a48f78a50f9931496b9fb", "private-candidates");

    private static string CohortHostDirectory(string workspace, bool replacement) =>
        Path.Combine(replacement ? OriginalWorkspace : workspace, "host");

    private const string ReplacementSpecificationPrefix = "# Calculation Journal — static-web qualification\n\nReplacement cohort: " + ReplacementCohort + "\n\n";

    private static void RequireReplacementHeader(JsonElement header, string commit)
    {
        Assert.Equal(commit, header.GetProperty("commit").GetString());
        Assert.Equal(ReplacementCohort, header.GetProperty("cohort").GetString());
        Assert.Equal(OriginalDisposition, header.GetProperty("originalDispositionSha256").GetString());
        Assert.Equal(OriginalCleanup, header.GetProperty("originalCleanupReceiptSha256").GetString());
        Assert.True(header.GetProperty("sourceBuildPreflightPassed").GetBoolean());
        Assert.True(header.GetProperty("originalEvidenceReadbackPassed").GetBoolean());
    }

    private static void RequireReplacementPackagePlan(ActualCandidateReviewPackage package)
    {
        Assert.StartsWith(ReplacementSpecificationPrefix, package.Specification, StringComparison.Ordinal);
        Assert.Equal(QualifiedCalculatorOutline.Tasks.Select(t => t.Id), package.Outline.Tasks.Select(t => t.Id));
        Assert.Equal(QualifiedCalculatorOutline.Tasks.SelectMany(t => t.AcceptanceCriteria),
            package.Outline.Tasks.SelectMany(t => t.AcceptanceCriteria));
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("wrong-commit", false)]
    [InlineData("wrong-cohort", false)]
    [InlineData("wrong-disposition", false)]
    [InlineData("wrong-cleanup", false)]
    [InlineData("no-preflight", false)]
    [InlineData("no-history-readback", false)]
    public void Replacement_header_requires_exact_commit_cohort_and_original_evidence(string control, bool accepted)
    {
        var commit = new string('a', 40);
        var header = JsonSerializer.SerializeToElement(new
        {
            commit = control == "wrong-commit" ? new string('b', 40) : commit,
            cohort = control == "wrong-cohort" ? "original" : ReplacementCohort,
            originalDispositionSha256 = control == "wrong-disposition" ? new string('0', 64) : OriginalDisposition,
            originalCleanupReceiptSha256 = control == "wrong-cleanup" ? new string('0', 64) : OriginalCleanup,
            sourceBuildPreflightPassed = control != "no-preflight",
            originalEvidenceReadbackPassed = control != "no-history-readback",
        });
        if (accepted)
        {
            RequireReplacementHeader(header, commit);
        }
        else
        {
            Assert.NotNull(Record.Exception(() => RequireReplacementHeader(header, commit)));
        }
    }

    // Inspect the existing retained database BEFORE opening a host that runs startup recovery.
    // No cloning, reset, migration, deletion, new lease file, or synthetic receipt.
    private static async Task RequireReplacementHistoryAsync(string workspace, string commit, bool afterPositive, CancellationToken token)
    {
        Assert.False(string.Equals(Path.GetFullPath(workspace), Path.GetFullPath(OriginalWorkspace), StringComparison.OrdinalIgnoreCase));
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var storage = new SqliteDatabase(CohortHostDirectory(workspace, true));
        Assert.True(File.Exists(storage.FilePath));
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

        Assert.False(await db.NativePilotAttempts.AnyAsync(a => a.CleanupPending, token));
        Assert.False(await db.NativeExecutionProposals.AnyAsync(p => p.State == NativeEvaluationProposalState.Proposed, token));
        Assert.False(await db.NativePilotAdmissions.AnyAsync(a => a.State == NativePilotAdmissionState.Prepared, token));
        Assert.False(await db.SourceSmokeReceipts.AnyAsync(r => !r.CleanupConfirmed, token));
        var obligations = await db.NativeDispatchObligations.AsNoTracking().ToListAsync(token);
        var archived = await db.NativeCleanupReceipts.AsNoTracking().ToListAsync(token);
        var disposition = Assert.Single(await db.NativeMissingJournalDispositions.AsNoTracking().ToListAsync(token));
        Assert.Equal(InterruptedAttempt, disposition.AttemptId);
        Assert.Equal(OriginalDisposition, disposition.ReceiptSha256);
        var old = Assert.Single(obligations, o => o.AttemptId == InterruptedAttempt);
        var recoveredPlan = disposition.RequireIntact(old);
        Assert.False(recoveredPlan.HistoricalExecutionKnown);
        var retiredAuthorization = await db.ActivityEvents.AsNoTracking().SingleAsync(e =>
            e.ReferenceType == "NativeQualificationExecution" && e.ReferenceId == InterruptedAttempt, token);
        Assert.Equal("NativeQualificationExecutionAuthorized", retiredAuthorization.Kind);
        Assert.Equal(ActivityActor.HumanOwner, retiredAuthorization.Actor);
        Assert.Equal(ActivityOrigin.HostObservation, retiredAuthorization.Origin);
        Assert.Equal(recoveredPlan.Binding.Identity.ProjectId, retiredAuthorization.ProjectId.Value);
        Assert.Equal(recoveredPlan.Binding.Identity.SourceFingerprint, retiredAuthorization.SourceSha256);
        Assert.Equal(JsonSerializer.Serialize(recoveredPlan.Binding.Authorization, new JsonSerializerOptions(JsonSerializerDefaults.Web)), retiredAuthorization.PayloadJson);
        Assert.Equal(OriginalCleanup, Assert.Single(archived, r => r.AttemptId == OriginalAttempt).ReceiptSha256);
        Assert.Equal(afterPositive ? 3 : 2, obligations.Count);
        Assert.Equal(afterPositive ? 2 : 1, archived.Count);
        Assert.Equal(afterPositive ? 4 : 3, await db.NativeEvaluationReviews.CountAsync(token));
        Assert.Equal(afterPositive ? 4 : 3, await db.NativeExecutionProposals.CountAsync(token));
        Assert.Equal(afterPositive ? 4 : 3, await db.NativePilotAdmissions.CountAsync(token));
        foreach (var obligation in obligations)
        {
            obligation.RequireIntact();
            Assert.Equal(NativeDispatchObligationState.Interrupted, obligation.State);
            Assert.True(await db.NativePilotAttempts.AnyAsync(a => a.AttemptId == obligation.AttemptId && !a.Historical && !a.CleanupPending, token));
            if (obligation.AttemptId != InterruptedAttempt)
            {
                Assert.Single(archived, r => r.AttemptId == obligation.AttemptId).RequireIntact(obligation);
            }

            var request = NativeCleanupObservationRequest.Create(obligation);
            NativePreviewJob.RequireDispatchAbsent(request);
            NativePreviewJob.RequireRecoveryAbsent(request);
        }

        var originalReport = Path.Combine(OriginalWorkspace, "owner-session-3e5d9df16e69404b9db37fc02d0fae5b.json");
        var originalPlan = await RequireCompletedAttemptAsync(db, originalReport, OriginalAttempt, "08d67400f9f268403d8a2839315e7c77859b738d",
            "post-recovery-positive", NativeQualificationExpectedOutcome.ChecksPassedNotVerified, "BUILD_FAILED", token);
        Assert.Equal("f4f43d8d6e69b95584de47d4719ddc87076accf784a15ef32847ae6c210b7f30", originalPlan.ExecutionPlanSha256);
        Assert.Equal("5b4a90e120c7dc7581b97a176dce6e0bc5c8abb8fa2ccaafadd4306dfaff597c",
            Assert.Single(archived, r => r.AttemptId == OriginalAttempt).JournalSha256);

        // Preserve and independently reconstruct BOTH original source identities, not merely their report filenames.
        var preparation = Path.Combine(Path.GetDirectoryName(OriginalWorkspace)!, "candidate-preparation.json");
        PrivateDataDirectory.ValidateFile(preparation);
        using var original = JsonDocument.Parse(await File.ReadAllBytesAsync(preparation, token));
        Assert.Equal(AcceptedCandidatePreparationCommit, original.RootElement.GetProperty("commit").GetString());
        var summaries = original.RootElement.GetProperty("candidates").Deserialize<ActualCandidateSummary[]>(CandidatePreparationJson)!;
        Assert.Equal(2, summaries.Length);
        foreach (var summary in summaries)
        {
            Assert.Equal(summary.Scenario + ".review.json", summary.ReviewFile);
            var file = Path.Combine(OriginalWorkspace, summary.ReviewFile);
            PrivateDataDirectory.ValidateFile(file);
            var bytes = await File.ReadAllBytesAsync(file, token);
            Assert.Equal(summary.ReviewFileSha256, Sha256Hex.Of(bytes).Value);
            var package = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(bytes, CandidatePreparationJson)!;
            Assert.Equal(summary.PackageSha256, package.PackageSha256);
            Assert.Equal(summary.ProjectId, package.ProjectId);
            Assert.Equal(summary.RunId, package.RunId);
            Assert.Equal(summary.SourceSha256, package.Scope.SourceFingerprint);
            Assert.Equal(summary.ArchiveSha256, package.ArchiveSha256);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, ProjectId.Parse(summary.ProjectId), summary.RunId, token);
            var scope = StaticWebVerificationScope.Preview(source);
            Assert.Equal(summary.SourceSha256, scope.SourceFingerprint);
            Assert.Equal(summary.LineageSha256, scope.LineageSha256);
            Assert.Equal(summary.ArchiveSha256, StaticWebSourceArchive.Build(source, scope.ReviewBindingSha256!).ArchiveSha256);
        }

        if (afterPositive)
        {
            var report = Environment.GetEnvironmentVariable("CA_V8_REPLACEMENT_POSITIVE_REPORT");
            Assert.NotNull(report);
            Assert.Equal(workspace, Path.GetDirectoryName(Path.GetFullPath(report)));
            var fresh = Assert.Single(obligations, o => o.AttemptId != InterruptedAttempt && o.AttemptId != OriginalAttempt);
            var result = await RequireCompletedAttemptAsync(db, report, fresh.AttemptId, commit, "positive",
                NativeQualificationExpectedOutcome.ChecksPassedNotVerified, "CHECKS_PASSED_NOT_VERIFIED", token);
            var packageFile = Path.Combine(workspace, "positive.review.json");
            PrivateDataDirectory.ValidateFile(packageFile);
            var package = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(await File.ReadAllBytesAsync(packageFile, token), CandidatePreparationJson)!;
            Assert.Equal(package.ProjectId, result.Preflight.Identity.ProjectId);
            Assert.Equal(package.ArchiveSha256, result.Preflight.Identity.ArchiveSha256);
            Assert.Equal(package.Scope.SourceFingerprint, result.Preflight.Identity.SourceFingerprint);
        }

        NativeCleanupObservationCoordinator.RequirePrivateJournalRoot();
        var journal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodingAssistant", "pilot-attempts");
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(journal),
            p => string.Equals(Path.GetFileName(p), "active", StringComparison.OrdinalIgnoreCase));
        foreach (var receipt in archived)
        {
            Assert.True(Directory.Exists(Path.Combine(journal, "attempt-" + receipt.AttemptId)));
        }

        await tx.RollbackAsync(token);
    }

    private static async Task<NativeQualificationExecutionPlan> RequireCompletedAttemptAsync(AppDbContext db, string report,
        string attempt, string commit, string scenario, NativeQualificationExpectedOutcome expected, string status, CancellationToken token)
    {
        PrivateDataDirectory.ValidateFile(report);
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(report, token));
        var root = document.RootElement;
        Assert.Equal(commit, root.GetProperty("commit").GetString());
        Assert.Equal(scenario, root.GetProperty("scenario").GetString());
        Assert.True(root.GetProperty("actualConsentSupplied").GetBoolean());
        Assert.False(root.GetProperty("executionEnabled").GetBoolean());
        Assert.Equal(status != "BUILD_FAILED", root.GetProperty("passed").GetBoolean());
        Assert.Equal(status == "BUILD_FAILED" ? "IndependentCleanupReadback" : "Complete", root.GetProperty("stage").GetString());
        var plan = root.GetProperty("executionPlan").Deserialize<NativeQualificationExecutionPlan>(CandidatePreparationJson)!;
        Assert.Equal(attempt, plan.Preflight.AttemptId);
        Assert.Equal(expected, plan.Preflight.ExpectedOutcome);
        Assert.Equal(plan.ExecutionPlanSha256, root.GetProperty("executionPlan").GetProperty("executionPlanSha256").GetString());
        var obligation = await db.NativeDispatchObligations.AsNoTracking().SingleAsync(o => o.AttemptId == attempt, token);
        Assert.Equal(plan.Preflight.RecoveryIdentitySha256, obligation.IdentitySha256);
        var row = await db.ActivityEvents.AsNoTracking().SingleAsync(e => e.ReferenceType == "NativeQualificationExecution" && e.ReferenceId == attempt, token);
        var authorization = NativeQualificationExecutionReceipt.Create(plan, row.CreatedUtc);
        Assert.Equal("NativeQualificationExecutionAuthorized", row.Kind);
        Assert.Equal(ActivityActor.HumanOwner, row.Actor);
        Assert.Equal(ActivityOrigin.HostObservation, row.Origin);
        Assert.Equal(plan.Preflight.Identity.ProjectId, row.ProjectId.Value);
        Assert.Equal(plan.Preflight.Identity.SourceFingerprint, row.SourceSha256);
        Assert.Equal(JsonSerializer.Serialize(authorization, new JsonSerializerOptions(JsonSerializerDefaults.Web)), row.PayloadJson);
        var result = root.GetProperty("executionResult").Deserialize<NativeQualificationExecutionResult>(CandidatePreparationJson)!;
        Assert.Equal(authorization, result.Authorization);
        var observed = NativeQualificationObservation.Validate(plan, authorization, result.Observation.ResponseJson);
        Assert.Equal(result.Observation, observed);
        Assert.Equal(status, observed.Status);
        Assert.Equal(status != "BUILD_FAILED", observed.MatchesExpectedOutcome);
        Assert.Equal(status == "BUILD_FAILED" ? 0 : 7, observed.Completed);
        var cleanup = await db.NativeCleanupReceipts.AsNoTracking().SingleAsync(r => r.AttemptId == attempt, token);
        cleanup.RequireIntact(obligation);
        Assert.Equal(cleanup.ReceiptSha256, result.CleanupReceiptSha256);
        Assert.Equal(cleanup.JournalSha256, observed.JournalSha256);
        return plan;
    }

    private static async Task RequireSourcePreflightAsync(ActualCandidateReviewPackage package, string file, CancellationToken token)
    {
        var result = await InspectSourcePreflightAsync(package, file, token);
        Assert.True(result.Passed, "Candidate rejected by frozen source build contract.");
    }

    private sealed record CandidatePreflightResult(bool Passed, string[] Hints);

    // Only the trusted, fixed parser is executed. Candidate content stays JSON data.
    // Distinguish well-formed source rejection from invalid input or transport failure.
    private static Task<CandidatePreflightResult> InspectSourcePreflightAsync(ActualCandidateReviewPackage package, string file, CancellationToken token) =>
        InspectSourcePreflightAsync(package.BinderPins, package.Scope.SourceFingerprint!, file, token);

    private static async Task<CandidatePreflightResult> InspectSourcePreflightAsync(NativeEvaluationBinderPins pins, string sourceSha256,
        string file, CancellationToken token)
    {
        const string frozen = "tools/m4/static_web_candidate_build.mjs";
        const string scriptName = "tools/m4/v2_candidate_source_preflight.mjs";
        var script = Path.Combine(pins.RepositoryRoot, scriptName);
        var scriptHash = Sha256Hex.Of(await File.ReadAllBytesAsync(script, token)).Value;
        EvaluationBinderPins.RequireFile(pins.NodeExecutable, pins.NodeSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, frozen), pins.ModulePins[frozen]);
        PrivateDataDirectory.ValidateFile(file);
        var fileHash = Sha256Hex.Of(await File.ReadAllBytesAsync(file, token)).Value;
        var info = new ProcessStartInfo(pins.NodeExecutable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("NODE_", StringComparison.OrdinalIgnoreCase) ||
            k.Equals("OPENSSL_CONF", StringComparison.OrdinalIgnoreCase) || k.Equals("OPENSSL_MODULES", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            info.Environment.Remove(key);
        }

        info.ArgumentList.Add(script);
        info.ArgumentList.Add(file);
        info.ArgumentList.Add(fileHash);
        info.ArgumentList.Add(sourceSha256);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Source preflight did not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        CandidatePreflightResult observed;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var raw = await stdout;
            Assert.Empty(await stderr);
            Assert.InRange(raw.Length, 1, 4096);
            using var result = JsonDocument.Parse(raw);
            var value = result.RootElement;
            Assert.Equal("SOURCE_ONLY_BUILD_PREFLIGHT", value.GetProperty("classification").GetString());
            Assert.Equal(sourceSha256, value.GetProperty("sourceSha256").GetString());
            Assert.Equal(fileHash, value.GetProperty("reviewFileSha256").GetString());
            Assert.False(value.GetProperty("generatedSourceExecuted").GetBoolean());
            Assert.False(value.GetProperty("executionEnabled").GetBoolean());
            var passed = value.GetProperty("passed").GetBoolean();
            Assert.Equal(value.GetProperty("javascriptSyntax").GetBoolean() && value.GetProperty("localAssetsLinked").GetBoolean() &&
                value.GetProperty("requiredAppAsset").GetBoolean() && !value.GetProperty("prohibitedDynamicCode").GetBoolean(), passed);
            Assert.Equal(passed ? 0 : 2, process.ExitCode);
            var hints = value.GetProperty("hints").Deserialize<string[]>(CandidatePreparationJson)!;
            Assert.InRange(hints.Length, 0, 5);
            Assert.All(hints, hint => Assert.Contains(hint, new[]
            {
                "REQUIRED_APP_JS_MISSING", "PROHIBITED_DYNAMIC_CODE_TOKEN", "NO_SEPARATE_JAVASCRIPT_ASSET",
                "RESTRICTED_MARKUP_OR_ASSET_CONTRACT_REJECTED", "CLASSIC_JAVASCRIPT_SYNTAX_REJECTED",
            }));
            observed = new CandidatePreflightResult(passed, hints);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }

        EvaluationBinderPins.RequireFile(script, scriptHash);
        EvaluationBinderPins.RequireFile(pins.NodeExecutable, pins.NodeSha256);
        EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, frozen), pins.ModulePins[frozen]);
        Assert.Equal(fileHash, Sha256Hex.Of(await File.ReadAllBytesAsync(file, token)).Value);
        return observed;
    }
}
