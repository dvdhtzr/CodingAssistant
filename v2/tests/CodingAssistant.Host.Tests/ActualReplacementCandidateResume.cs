using System.Text.Json;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed record ReplacementResume(string ProjectId, string RunId, string ReportSha256);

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
        Assert.Equal("575d44ca9191e708e69b8a3c44b78afe335ca1d4", row.GetProperty("commit").GetString());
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
        Assert.Equal(1, row.GetProperty("generation").GetInt32());
        Assert.Empty(row.GetProperty("candidates").EnumerateArray());
        Assert.Empty(row.GetProperty("preflightRejectedGenerations").EnumerateArray());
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
        return new ReplacementResume(project, run, Sha256Hex.Of(bytes).Value);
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
