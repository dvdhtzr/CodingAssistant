using System.Text.Json.Nodes;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Domain.Tests;

public sealed class SourceSmokeResultTests
{
    private static JsonObject Report() => new()
    {
        ["status"] = "SMOKE_PASS_NOT_VERIFIED",
        ["generatedArtifactVerified"] = false,
        ["independentFunctionalVerification"] = false,
        ["browserSandbox"] = "DISABLED_CONTAINER_ONLY",
        ["passed"] = 9,
        ["required"] = 9,
        ["containerRemoved"] = true,
        ["reason"] = null,
        ["checks"] = new JsonObject
        {
            ["exact_source_hashes"] = true,
            ["non_root"] = true,
            ["no_host_mounts"] = true,
            ["root_write_denied"] = true,
            ["network_denied"] = true,
            ["javascript_syntax"] = true,
            ["local_assets_linked"] = true,
            ["browser_rendered"] = true,
            ["source_integrity_unchanged"] = true,
        },
    };

    [Fact]
    public void Complete_report_remains_smoke_only()
    {
        var result = SourceSmokeResult.Parse(Report().ToJsonString());
        Assert.Equal("SMOKE_PASS_NOT_VERIFIED", result.Status);
        Assert.Equal(9, result.Passed);
        Assert.Equal(9, result.Required);
        Assert.True(result.ContainerRemoved);
        Assert.Equal("DISABLED_CONTAINER_ONLY", result.BrowserSandbox);
        Assert.Equal(9, result.Checks.Count);
        Assert.False(result.Verified);
    }

    [Theory]
    [InlineData("generatedArtifactVerified", true)]
    [InlineData("independentFunctionalVerification", true)]
    [InlineData("containerRemoved", false)]
    [InlineData("runtimeProfileQualified", true)]
    [InlineData("modelInvoked", true)]
    public void Forged_promotion_or_missing_cleanup_is_blocked(string field, bool value)
    {
        var report = Report();
        report[field] = value;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
    }

    [Theory]
    [InlineData("status", "VERIFIED")]
    [InlineData("browserSandbox", "ENABLED")]
    [InlineData("reason", "/private/source/secret.txt")]
    public void Unsafe_status_sandbox_or_reason_is_rejected(string field, string value)
    {
        var report = Report();
        report[field] = value;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
    }

    [Theory]
    [InlineData("passed", 8)]
    [InlineData("required", 8)]
    [InlineData("passed", -1)]
    public void Contradictory_counts_are_blocked(string field, int value)
    {
        var report = Report();
        report[field] = value;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
    }

    [Fact]
    public void Missing_false_extra_and_duplicate_checks_never_pass()
    {
        var report = Report();
        var checks = report["checks"]!.AsObject();
        checks["browser_rendered"] = false;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
        checks.Remove("browser_rendered");
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
        checks["browser_rendered"] = true;
        checks["invented_check"] = true;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
        var raw = Report().ToJsonString().Replace("\"browser_rendered\":true", "\"browser_rendered\":true,\"browser_rendered\":true", StringComparison.Ordinal);
        AssertBlocked(SourceSmokeResult.Parse(raw));
    }

    [Fact]
    public void Functional_failure_is_distinct_from_containment_failure()
    {
        var report = Report();
        report["status"] = "SMOKE_TEST_FAILED";
        report["passed"] = 8;
        report["reason"] = "SOURCE_SMOKE_CHECKS_FAILED";
        report["checks"]!["browser_rendered"] = false;
        var failed = SourceSmokeResult.Parse(report.ToJsonString());
        Assert.Equal("SMOKE_TEST_FAILED", failed.Status);
        Assert.False(failed.Verified);
        report["checks"]!["browser_rendered"] = true;
        report["checks"]!["network_denied"] = false;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
    }

    [Fact]
    public void Honest_blocked_report_can_never_certify_source()
    {
        var report = Report();
        report["status"] = "BLOCKED";
        report["containerRemoved"] = false;
        report["reason"] = "CONTAINER_CLEANUP_UNCONFIRMED";
        var result = SourceSmokeResult.Parse(report.ToJsonString());
        Assert.Equal("BLOCKED", result.Status);
        Assert.Equal("CONTAINER_CLEANUP_UNCONFIRMED", result.Reason);
        Assert.False(result.ContainerRemoved);
        Assert.False(result.Verified);
        report["checks"] = null;
        report["passed"] = 0;
        Assert.Equal("BLOCKED", SourceSmokeResult.Parse(report.ToJsonString()).Status);
        report["passed"] = 9;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"malicious\":\"VERIFIED\"}")]
    [InlineData("{\"status\":false}")]
    public void Unknown_or_malformed_report_is_blocked(string? raw) => AssertBlocked(SourceSmokeResult.Parse(raw));

    [Fact]
    public void Duplicate_top_level_property_oversized_and_unknown_extension_are_blocked()
    {
        AssertBlocked(SourceSmokeResult.Parse(Report().ToJsonString().Insert(1, "\"status\":\"SMOKE_PASS_NOT_VERIFIED\",")));
        AssertBlocked(SourceSmokeResult.Parse(new string('x', 16001)));
        var report = Report();
        report["verified"] = true;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
    }

    [Fact]
    public void Host_metadata_can_be_parsed_but_never_qualifies_the_runtime()
    {
        var report = Report();
        report["schemaVersion"] = 1;
        report["kind"] = "OWNER_INVOKED_DOCKER_SOURCE_SMOKE";
        report["recordedAtUtc"] = "2026-12-02T12:00:00Z";
        report["imageTag"] = "fixture";
        report["imageId"] = "sha256:" + new string('a', 64);
        report["archiveSha256"] = new string('b', 64);
        report["sourceSha256"] = new string('c', 64);
        report["sourceFiles"] = 2;
        report["modelInvoked"] = false;
        report["dockerNetwork"] = "none";
        report["hostMounts"] = 0;
        report["runtimeProfileQualified"] = false;
        Assert.Equal("SMOKE_PASS_NOT_VERIFIED", SourceSmokeResult.Parse(report.ToJsonString()).Status);
        report["hostMounts"] = 1;
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
        report["hostMounts"] = 0;
        report["dockerNetwork"] = "bridge";
        AssertBlocked(SourceSmokeResult.Parse(report.ToJsonString()));
    }

    private static void AssertBlocked(SourceSmokeResult result)
    {
        Assert.Equal("BLOCKED", result.Status);
        Assert.Equal("RUNNER_RESPONSE_INVALID", result.Reason);
        Assert.Equal(0, result.Passed);
        Assert.False(result.Verified);
        Assert.Empty(result.Checks);
    }
}
