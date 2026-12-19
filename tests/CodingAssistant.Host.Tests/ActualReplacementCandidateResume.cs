using System.Text.Json;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string ResumePreparationCommit = "575d44ca9191e708e69b8a3c44b78afe335ca1d4";

    private sealed record PriorRejectedGeneration(string Scenario, int Generation, string ProjectId, string RunId,
        string SourceFingerprint, string ArchiveSha256, string PackageSha256, string ReviewFile,
        string ReviewFileSha256, string[] Hints);

    private sealed record ReplacementResume(string ProjectId, string RunId, int Generation, string ReportSha256,
        string Workspace, PriorRejectedGeneration[] Rejected);

    private static async Task<ReplacementResume?> ReadReplacementResumeAsync(string model, string digest, string qaModel,
        string qaDigest, string version, CancellationToken token)
    {
        var supplied = Environment.GetEnvironmentVariable("CA_V8_REPLACEMENT_RESUME_REPORT");
        if (string.IsNullOrWhiteSpace(supplied))
        {
            throw new InvalidOperationException("Retained generation report required.");
        }

        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-ActualCandidatePreparation", "575d44ca9191-c040d008bba344bd8c1b761243063a6e", "candidate-preparation.json");
        Assert.Equal(expected, Path.GetFullPath(supplied));
        PrivateDataDirectory.ValidateFile(expected);
        Assert.InRange(new FileInfo(expected).Length, 1L, 1048576L);
        var bytes = await File.ReadAllBytesAsync(expected, token);
        using var doc = JsonDocument.Parse(bytes);
        var row = doc.RootElement;
        Assert.Equal(ResumePreparationCommit, row.GetProperty("commit").GetString());
        Assert.Equal(ReplacementCohort, row.GetProperty("cohort").GetString());
        Assert.Equal("OWNER_LOCAL_ACTUAL_SOURCE_PREPARATION_NO_EXECUTION", row.GetProperty("classification").GetString());
        Assert.Equal(CandidatePreparationVersion, row.GetProperty("version").GetString());
        Assert.Equal(Path.Combine(Path.GetDirectoryName(expected)!, "private-candidates"), row.GetProperty("workspace").GetString());
        Assert.Equal(OriginalDisposition, row.GetProperty("originalDispositionSha256").GetString());
        Assert.Equal(OriginalCleanup, row.GetProperty("originalCleanupReceiptSha256").GetString());
        Assert.True(row.GetProperty("originalEvidenceReadbackPassed").GetBoolean());
        Assert.True(row.GetProperty("fixturePlanning").GetBoolean());
        Assert.True(row.GetProperty("actualInferenceRequested").GetBoolean());
        Assert.False(row.GetProperty("passed").GetBoolean());
        Assert.Equal("positive:SourceProvenanceAndMapping", row.GetProperty("stage").GetString());
        Assert.Equal("Xunit.Sdk.EqualException", row.GetProperty("failureType").GetString());
        Assert.Equal("Succeeded", row.GetProperty("lastJobState").GetString());
        var generation = row.GetProperty("generation").GetInt32();
        Assert.Empty(row.GetProperty("candidates").EnumerateArray());
        var rejected = row.GetProperty("preflightRejectedGenerations").Deserialize<PriorRejectedGeneration[]>(CandidatePreparationJson)!;
        RequireResumeSequence(generation, rejected.Select(item => item.Generation));
        Assert.All(rejected, item => Assert.Equal("positive", item.Scenario));
        foreach (var flag in new[] { "generatedSourceExecuted", "coverageApproved", "executionPlanPrepared",
            "actualConsentSupplied", "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(row.GetProperty(flag).GetBoolean());
        }

        Assert.Equal(model, row.GetProperty("model").GetString());
        Assert.Equal(digest, row.GetProperty("modelDigest").GetString());
        Assert.Equal(qaModel, row.GetProperty("qaModel").GetString());
        Assert.Equal(qaDigest, row.GetProperty("qaModelDigest").GetString());
        Assert.Equal(version, row.GetProperty("serverVersion").GetString());
        var project = HexId.Require(row.GetProperty("activeProject").GetString()!);
        var run = HexId.Require(row.GetProperty("activeRun").GetString()!);
        Assert.Equal(rejected.Length + 1, rejected.Select(item => HexId.Require(item.ProjectId)).Append(project).Distinct().Count());
        Assert.Equal(rejected.Length + 1, rejected.Select(item => HexId.Require(item.RunId)).Append(run).Distinct().Count());
        var workspace = Path.Combine(Path.GetDirectoryName(expected)!, "private-candidates");
        return new ReplacementResume(project, run, generation, Sha256Hex.Of(bytes).Value, workspace, rejected);
    }

    private static void RequireResumeSequence(int generation, IEnumerable<int> rejected)
    {
        Assert.InRange(generation, 1, 3);
        Assert.Equal(Enumerable.Range(1, generation - 1), rejected);
    }

    [Theory]
    [InlineData(1, new int[0], true)]
    [InlineData(2, new[] { 1 }, true)]
    [InlineData(3, new[] { 1, 2 }, true)]
    [InlineData(2, new int[0], false)]
    [InlineData(3, new[] { 1, 1 }, false)]
    [InlineData(3, new[] { 2, 1 }, false)]
    [InlineData(4, new[] { 1, 2, 3 }, false)]
    public void Replacement_resume_preserves_the_original_generation_budget(int generation, int[] rejected, bool expected)
    {
        if (expected)
        {
            RequireResumeSequence(generation, rejected);
        }
        else
        {
            Assert.NotNull(Record.Exception(() => RequireResumeSequence(generation, rejected)));
        }
    }

    private static async Task<string[]> RevalidatePriorRejectedGenerationsAsync(IServiceProvider services, ReplacementResume resume,
        string workspace, string model, string digest, string qaModel, string qaDigest, string version,
        NativeEvaluationBinderPins pins, string[] receipts, List<object> rejected, CancellationToken token)
    {
        string[] lastHints = [];
        foreach (var prior in resume.Rejected)
        {
            Assert.Equal("positive.generation-" + prior.Generation + ".review.json", prior.ReviewFile);
            var path = Path.Combine(resume.Workspace, prior.ReviewFile);
            PrivateDataDirectory.ValidateFile(path);
            Assert.InRange(new FileInfo(path).Length, 1L, 2097152L);
            var bytes = await File.ReadAllBytesAsync(path, token);
            Assert.Equal(prior.ReviewFileSha256, Sha256Hex.Of(bytes).Value);
            var saved = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(bytes, CandidatePreparationJson)!;
            Assert.Equal(ResumePreparationCommit, saved.Commit);
            Assert.Equal(prior.ProjectId, saved.ProjectId);
            Assert.Equal(prior.RunId, saved.RunId);
            Assert.Equal(prior.SourceFingerprint, saved.Scope.SourceFingerprint);
            Assert.Equal(prior.ArchiveSha256, saved.ArchiveSha256);
            Assert.Equal(prior.PackageSha256, saved.PackageSha256);
            RequireReplacementPackagePlan(saved);
            Assert.Contains("Implement all arithmetic and history requirements including persistence across page reload", saved.Specification, StringComparison.Ordinal);
            var current = await CaptureActualCandidateAsync(services, "positive", ProjectId.Parse(prior.ProjectId), prior.RunId,
                ResumePreparationCommit, model, digest, qaModel, qaDigest, version, pins, receipts, token, allowScopeRejection: true);
            Assert.Equal(saved.PackageSha256, current.PackageSha256);
            var preflight = await InspectSourcePreflightAsync(current, path, token);
            Assert.False(preflight.Passed);
            Assert.Equal(prior.Hints, preflight.Hints);
            var retained = Path.Combine(workspace, prior.ReviewFile);
            File.Copy(path, retained, overwrite: false);
            PrivateDataDirectory.ValidateFile(retained);
            Assert.Equal(prior.ReviewFileSha256, Sha256Hex.Of(await File.ReadAllBytesAsync(retained, token)).Value);
            rejected.Add(prior);
            lastHints = preflight.Hints;
        }

        return lastHints;
    }

    private static bool IsSourceOnlyScopeRejection(string status, IReadOnlyList<string> blockers) =>
        status == "BLOCKED" && blockers.Count > 0 && blockers.All(blocker => blocker is
            "MISSING_ROOT_INDEX_HTML" or "SOURCE_EXTENSION_OUT_OF_PROFILE" or "STATIC_SOURCE_PREFLIGHT_HAS_FINDINGS");

    [Theory]
    [InlineData("BLOCKED", "STATIC_SOURCE_PREFLIGHT_HAS_FINDINGS", true)]
    [InlineData("BLOCKED", "MISSING_ROOT_INDEX_HTML", true)]
    [InlineData("BLOCKED", "SOURCE_EXTENSION_OUT_OF_PROFILE", true)]
    [InlineData("BLOCKED", "SOURCE_LINEAGE_INCOMPLETE", false)]
    [InlineData("BLOCKED", "APPROVED_PLAN_MISMATCH", false)]
    [InlineData("BLOCKED", "SOURCE_FILE_HASH_MISMATCH", false)]
    [InlineData("BLOCKED", "SOURCE_NOT_LATEST", false)]
    [InlineData("SCOPE_CANDIDATE", "MISSING_ROOT_INDEX_HTML", false)]
    public void Replacement_retry_admits_only_source_compatibility_rejection(string status, string blocker, bool expected)
    {
        Assert.Equal(expected, IsSourceOnlyScopeRejection(status, [blocker]));
        Assert.False(IsSourceOnlyScopeRejection("BLOCKED", [blocker, "SOURCE_LINEAGE_INCOMPLETE"]));
        Assert.False(IsSourceOnlyScopeRejection("BLOCKED", []));
    }

    private sealed record CandidateScopeRejection(string ProjectId, string RunId, string SourceFingerprint,
        StaticWebVerificationScopePreview Scope, string[] FindingCodes, string[] Hints,
        IReadOnlyList<ActualCandidateSourceReceipt> Provenance, IReadOnlyList<EngineeringSourceFile> SourceFiles)
    {
        public bool GeneratedSourceExecuted => false;
        public bool ExecutionEnabled => false;
    }

    private sealed class CandidateScopeRejectedException(CandidateScopeRejection evidence)
        : Exception("Source-only scope compatibility rejection.")
    {
        internal CandidateScopeRejection Evidence { get; } = evidence;
    }
}
