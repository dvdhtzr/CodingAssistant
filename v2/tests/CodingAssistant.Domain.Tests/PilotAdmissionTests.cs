using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class PilotAdmissionTests
{
    private static string Hash(string value) => Sha256Hex.Of(value).Value;

    private static string Id(int value) => value.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonObject Attempts(int first, params string[] names)
    {
        var result = new JsonObject();
        for (var i = 0; i < names.Length; i++)
        {
            result[names[i]] = new JsonObject { ["attemptId"] = Id(first + i) };
        }

        return result;
    }

    private static JsonObject History() => new()
    {
        ["attempts"] = Attempts(1, "working", "broken", "spoof", "cancel", "crash"),
        ["boundary"] = new JsonObject { ["attemptId"] = Id(6) },
        ["buildQualification"] = new JsonObject
        {
            ["attempts"] = Attempts(7, "build-working", "build-broken", "build-spoof", "build-missing-asset", "build-invalid-syntax"),
        },
        ["dispatchQualification"] = new JsonObject { ["attempts"] = Attempts(12, "working", "cancel", "crash") },
        ["jobQualification"] = new JsonObject { ["attempts"] = Attempts(15, "build-working", "build-spoof", "build-missing-asset", "crash") },
        ["jobIoQualification"] = new JsonObject { ["attempts"] = Attempts(19, "build-working", "build-spoof", "build-missing-asset", "cancellation", "crash") },
    };

    private static PilotTransportSelection Selection() => new(Id(24), Hash("admission"), Hash("candidate"), Hash("archive"),
        Hash("dispatch"), Hash("policy"), Hash("adapter"), Hash("evaluator"), "fixture-engine", Hash("source"), 1);

    private static JsonObject Transport(PilotTransportSelection selection) => new()
    {
        ["schemaVersion"] = 1,
        ["status"] = "CANDIDATE_TRANSPORT_PREPARED_ONLY",
        ["attemptId"] = selection.AttemptId,
        ["admissionSha256"] = selection.AdmissionSha256,
        ["candidateSha256"] = selection.CandidateSha256,
        ["archiveSha256"] = selection.ArchiveSha256,
        ["completeEvidenceSha256"] = selection.CompleteEvidenceSha256,
        ["policySha256"] = selection.PolicySha256,
        ["adapterSha256"] = selection.AdapterSha256,
        ["evaluatorSha256"] = selection.EvaluatorSha256,
        ["engineId"] = selection.EngineId,
        ["sourceFingerprint"] = selection.SourceFingerprint,
        ["assetCount"] = selection.AssetCount,
        ["payloadSha256"] = Hash("payload"),
        ["transportSha256"] = Hash("transport"),
        ["transportBytes"] = 100,
        ["executionEnabled"] = false,
        ["runtimeQualified"] = false,
        ["generatedArtifactVerified"] = false,
    };

    [Fact]
    public void Every_historical_attempt_is_reserved_and_new_identity_is_preview_only()
    {
        var history = JsonSerializer.SerializeToElement(History());
        PilotHistoricalAttempts.RequireFresh(history, Id(24));
        for (var i = 1; i <= 23; i++)
        {
            Assert.Equal(ErrorCode.PilotAdmissionAttemptReused, Assert.Throws<DomainException>(() =>
                PilotHistoricalAttempts.RequireFresh(history, Id(i))).Error);
        }
    }

    [Fact]
    public void Missing_duplicate_and_renamed_historical_cases_fail_closed()
    {
        var history = History();
        history["jobIoQualification"]!["attempts"]!["crash"]!["attemptId"] = Id(1);
        Assert.Equal(ErrorCode.PilotHostResponseInvalid, Assert.Throws<DomainException>(() =>
            PilotHistoricalAttempts.RequireFresh(JsonSerializer.SerializeToElement(history), Id(24))).Error);
        history = History();
        history.Remove("jobIoQualification");
        Assert.Equal(ErrorCode.PilotJobIoEvidenceRequired, Assert.Throws<DomainException>(() =>
            PilotHistoricalAttempts.RequireFresh(JsonSerializer.SerializeToElement(history), Id(24))).Error);
        history = History();
        var attempts = history["attempts"]!.AsObject();
        attempts.Remove("working");
        attempts["invented"] = new JsonObject { ["attemptId"] = Id(1) };
        Assert.Throws<DomainException>(() => PilotHistoricalAttempts.RequireFresh(JsonSerializer.SerializeToElement(history), Id(24)));
    }

    [Theory]
    [InlineData("attemptId")]
    [InlineData("admissionSha256")]
    [InlineData("candidateSha256")]
    [InlineData("archiveSha256")]
    [InlineData("completeEvidenceSha256")]
    [InlineData("policySha256")]
    [InlineData("adapterSha256")]
    [InlineData("evaluatorSha256")]
    [InlineData("engineId")]
    [InlineData("sourceFingerprint")]
    public void Transport_identity_cannot_be_substituted(string field)
    {
        var selection = Selection();
        var report = Transport(selection);
        report[field] = Hash("changed");
        Assert.Equal(ErrorCode.PilotTransportResponseInvalid, Assert.Throws<DomainException>(() =>
            PilotTransportPreview.Validate(report.ToJsonString(), selection)).Error);
    }

    [Theory]
    [InlineData("executionEnabled")]
    [InlineData("runtimeQualified")]
    [InlineData("generatedArtifactVerified")]
    public void Forged_transport_promotion_is_denied(string field)
    {
        var selection = Selection();
        var report = Transport(selection);
        report[field] = true;
        Assert.Throws<DomainException>(() => PilotTransportPreview.Validate(report.ToJsonString(), selection));
    }

    [Fact]
    public void Transport_requires_exact_fields_valid_bounds_and_no_duplicate_keys()
    {
        var selection = Selection();
        var report = Transport(selection);
        Assert.Equal(Hash("transport"), PilotTransportPreview.Validate(report.ToJsonString(), selection).TransportSha256);
        report["transportBytes"] = 4194305;
        Assert.Throws<DomainException>(() => PilotTransportPreview.Validate(report.ToJsonString(), selection));
        report = Transport(selection);
        report["assetCount"] = 2;
        Assert.Throws<DomainException>(() => PilotTransportPreview.Validate(report.ToJsonString(), selection));
        report = Transport(selection);
        report["payloadSha256"] = "not-a-digest";
        Assert.Throws<DomainException>(() => PilotTransportPreview.Validate(report.ToJsonString(), selection));
        var raw = Transport(selection).ToJsonString();
        Assert.Throws<DomainException>(() => PilotTransportPreview.Validate(raw.Insert(1, "\"schemaVersion\":1,"), selection));
        Assert.Throws<DomainException>(() => PilotTransportPreview.Validate(new string('x', 16001), selection));
        report = Transport(selection);
        report["unknown"] = true;
        Assert.Throws<DomainException>(() => PilotTransportPreview.Validate(report.ToJsonString(), selection));
    }

    [Fact]
    public void Consent_is_exact_current_and_never_opens_either_gate()
    {
        var selection = Selection();
        var transport = PilotTransportPreview.Validate(Transport(selection).ToJsonString(), selection);
        var history = JsonSerializer.SerializeToElement(History());
        var binding = new PilotConsentBinding(ProjectId.New(), Id(30), Hash("authorization"), Hash("pilot binding"),
            Hash("job io evidence"), Hash("lineage"), Hash("review binding"), Hash("runtime profile"));
        var prepared = PilotConsentPreview.Prepare(binding, selection, transport, history);
        Assert.Equal(prepared.ConsentSha256, PilotConsentPreview.Prepare(binding, selection, transport, history).ConsentSha256);
        Assert.NotEqual(prepared.ConsentSha256, PilotConsentPreview.Prepare(
            binding with { LineageSha256 = Hash("changed lineage") }, selection, transport, history).ConsentSha256);
        var changedHistory = History();
        changedHistory["boundary"]!["attemptId"] = Id(25);
        Assert.NotEqual(prepared.ConsentSha256, PilotConsentPreview.Prepare(
            binding, selection, transport, JsonSerializer.SerializeToElement(changedHistory)).ConsentSha256);
        Assert.False(prepared.ExecutionEnabled);
        Assert.False(prepared.RuntimeQualified);
        Assert.Equal(ErrorCode.PilotAdmissionConfirmationRequired, Assert.Throws<DomainException>(() =>
            prepared.AuthorizeClosed(binding, "AUTHORIZE PILOT " + binding.AuthorizationSha256)).Error);
        Assert.Equal(ErrorCode.PilotAdmissionNotCurrent, Assert.Throws<DomainException>(() =>
            prepared.AuthorizeClosed(binding with { ReviewBindingSha256 = Hash("changed") }, "AUTHORIZE PILOT " + prepared.ConsentSha256)).Error);
        Assert.Equal(ErrorCode.EvaluationRuntimeUnqualified, Assert.Throws<DomainException>(() =>
            prepared.AuthorizeClosed(binding, "AUTHORIZE PILOT " + prepared.ConsentSha256)).Error);
        Assert.Equal(ErrorCode.EvaluationExecutionAdapterNotQualified, Assert.Throws<DomainException>(() =>
            PilotConsentPreview.RequireClosedPolicy(true, true)).Error);
    }
}
