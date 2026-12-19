using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas.Tests;

/// <summary>V7 negative-first baseline: source inspection is not executable admission or independent evidence.</summary>
public sealed class ExecutionPreflightNegativeTests
{
    private static EngineeringSourceFile File(string path, string content) =>
        new(path, "Fixture source", content, Sha256Hex.Of(content).Value, "task-1", "2026-12-02T12:00:00Z");

    private static SourceSnapshot Snapshot(string state, params EngineeringSourceFile[] files) =>
        new(new SourceSnapshotRun(new string('a', 32), state), files);

    [Theory]
    [InlineData("../outside.js", "UNRESOLVED_ASSET_REFERENCE")]
    [InlineData("https://example.invalid/app.js", "UNRESOLVED_ASSET_REFERENCE")]
    [InlineData("//example.invalid/app.js", "UNRESOLVED_ASSET_REFERENCE")]
    [InlineData("missing.js", "MISSING_LINKED_ASSET")]
    [InlineData("file:///outside/app.js", "UNRESOLVED_ASSET_REFERENCE")]
    public void External_escaping_or_missing_assets_cannot_pass_static_preflight(string reference, string code)
    {
        var snapshot = Snapshot("Generated", File("index.html",
            $"<!doctype html><html><body><script src=\"{reference}\"></script></body></html>"));

        var preflight = StaticWebSourcePreflight.Inspect(snapshot);

        Assert.Equal("POTENTIAL_ISSUES", preflight.Status);
        Assert.Contains(preflight.Findings, finding => finding.Code == code && finding.Severity == "Error");
        Assert.Equal("GENERATED_NOT_TESTED", preflight.VerificationStatus);
        Assert.False(ProjectSourceReadiness.Inspect(snapshot).ExecutionAvailable);
    }

    [Fact]
    public void Disconnected_script_is_not_independent_functional_evidence()
    {
        var snapshot = Snapshot("Generated", File("index.html", "<!doctype html><html><body><button>Go</button></body></html>"),
            File("app.js", "document.querySelector('#go');"));

        var preflight = StaticWebSourcePreflight.Inspect(snapshot);

        Assert.Contains(preflight.Findings, finding => finding.Code == "NO_LINKED_JAVASCRIPT");
        Assert.Contains(preflight.Findings, finding => finding.Code == "SELECTOR_NOT_DECLARED");
        Assert.Equal("GENERATED_NOT_TESTED", preflight.VerificationStatus);
        Assert.False(ProjectSourceReadiness.Inspect(snapshot).ExecutionAvailable);
    }

    [Fact]
    public void Even_clean_linked_source_is_neither_verified_nor_executable()
    {
        var snapshot = Snapshot("Generated",
            File("index.html", "<!doctype html><html><body><button id=\"go\">Go</button><script src=\"app.js\"></script></body></html>"),
            File("app.js", "document.getElementById('go');"));

        var preflight = StaticWebSourcePreflight.Inspect(snapshot);
        var readiness = ProjectSourceReadiness.Inspect(snapshot);

        Assert.Equal("NO_ISSUES_DETECTED", preflight.Status);
        Assert.Empty(preflight.Findings);
        Assert.Equal(SourceFingerprints.Of(snapshot.Files), preflight.SourceSha256);
        Assert.Equal("GENERATED_NOT_TESTED", preflight.VerificationStatus);
        Assert.Equal("GENERATED_NOT_TESTED", readiness.VerificationStatus);
        Assert.False(readiness.ExecutionAvailable);
    }

    [Fact]
    public void A_running_source_snapshot_has_no_admissible_fingerprint()
    {
        var snapshot = Snapshot("Running", File("index.html", "<!doctype html><html><body>Pending</body></html>"));

        var preflight = StaticWebSourcePreflight.Inspect(snapshot);
        var readiness = ProjectSourceReadiness.Inspect(snapshot);

        Assert.Equal("PENDING_SOURCE", preflight.Status);
        Assert.Null(preflight.SourceSha256);
        Assert.Null(readiness.SourceSha256);
        Assert.Equal("GENERATED_NOT_TESTED", preflight.VerificationStatus);
        Assert.False(readiness.ExecutionAvailable);
    }

    [Fact]
    public void Missing_source_has_no_admissible_fingerprint()
    {
        var snapshot = Snapshot("Generated");
        var preflight = StaticWebSourcePreflight.Inspect(snapshot);
        var readiness = ProjectSourceReadiness.Inspect(snapshot);

        Assert.Equal("NO_SAVED_SOURCE", preflight.Status);
        Assert.Null(preflight.SourceSha256);
        Assert.Null(readiness.SourceSha256);
        Assert.Equal("GENERATED_NOT_TESTED", preflight.VerificationStatus);
        Assert.False(readiness.ExecutionAvailable);
    }
}
