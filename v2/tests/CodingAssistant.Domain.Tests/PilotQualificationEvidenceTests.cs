using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using static CodingAssistant.Tests.Shared.PilotQualificationFixture;

namespace CodingAssistant.Domain.Tests;

public sealed class PilotQualificationEvidenceTests
{
    private static void Validate(JsonObject report)
    {
        using var document = JsonDocument.Parse(report.ToJsonString());
        PilotQualificationEvidence.Validate(document.RootElement);
    }

    [Fact]
    public void Complete_synthetic_summary_is_valid_without_promoting_runtime()
    {
        Validate(Report());
    }

    [Theory]
    [InlineData("completeEvidenceSha256")]
    [InlineData("qualifiedEvidenceSha256")]
    [InlineData("dispatchEvidenceSha256")]
    [InlineData("jobEvidenceSha256")]
    [InlineData("jobIoEvidenceSha256")]
    public void Each_legacy_chain_link_is_required(string digest)
    {
        var report = Report();
        report[digest] = Hash("substitution");
        Assert.Throws<DomainException>(() => Validate(report));
    }

    [Theory]
    [InlineData("hostProvenanceEstablished")]
    [InlineData("runtimeQualified")]
    [InlineData("executionEnabled")]
    [InlineData("generatedArtifactVerified")]
    public void False_promotion_flags_are_mandatory(string flag)
    {
        var report = Report();
        report[flag] = true;
        Assert.Throws<DomainException>(() => Validate(report));
    }

    [Theory]
    [InlineData("nodeSha256")]
    [InlineData("dockerSha256")]
    [InlineData("adapterSha256")]
    [InlineData("modulePinsSha256")]
    public void Rehashed_io_binding_cannot_disagree_with_job(string name)
    {
        var report = Report();
        report["jobIoQualification"]![name] = Hash("changed");
        Rechain(report);
        Assert.Throws<DomainException>(() => Validate(report));
    }

    [Fact]
    public void Rehashed_unsafe_policy_is_rejected()
    {
        var report = Report();
        report["policy"]!["network"] = "host";
        report["policySha256"] = Hash(report["policy"]!.ToJsonString());
        Assert.Throws<DomainException>(() => Validate(report));
    }

    [Fact]
    public void Missing_stage_unknown_nested_property_duplicate_key_and_reused_attempt_are_rejected()
    {
        var report = Report();
        report.Remove("jobIoQualification");
        Assert.Throws<DomainException>(() => Validate(report));
        report = Report();
        report["jobQualification"]!["unknown"] = true;
        Rechain(report);
        Assert.Throws<DomainException>(() => Validate(report));
        using var duplicate = JsonDocument.Parse(Report().ToJsonString().Insert(1, "\"schemaVersion\":1,"));
        Assert.Throws<DomainException>(() => PilotQualificationEvidence.Validate(duplicate.RootElement));
        report = Report();
        report["jobIoQualification"]!["attempts"]!["crash"]!["attemptId"] =
            report["attempts"]!["working"]!["attemptId"]!.DeepClone();
        Rechain(report);
        Assert.Throws<DomainException>(() => Validate(report));
    }

    [Fact]
    public void Rehashed_fixed_and_interruption_receipts_cannot_be_identical()
    {
        var report = Report();
        report["jobIoQualification"]!["fixedReceiptSha256"] =
            report["jobIoQualification"]!["interruptionReceiptSha256"]!.DeepClone();
        Rechain(report);
        Assert.Throws<DomainException>(() => Validate(report));
    }
}
