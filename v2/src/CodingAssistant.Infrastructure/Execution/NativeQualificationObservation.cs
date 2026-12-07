using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

// A host-owned response, not delivery evidence. Recompute classification independently;
// even a complete successful qualification result is CHECKS_PASSED_NOT_VERIFIED.
internal sealed record NativeQualificationObservation(string Status, string JournalSha256, string ResponseSha256,
    int Passed, int Completed, int Required, bool MatchesExpectedOutcome, string ResponseJson)
{
    private static readonly string[] Cases =
    [
        "mouse_2_plus_3_equals_5", "keyboard_12_5_divided_by_2", "decimal_0_1_plus_0_2",
        "backspace_and_divide_by_zero", "back_and_history_recall", "history_survives_page_reload",
        "history_survives_browser_restart",
    ];

    private static readonly string[] Security =
    [
        "nonroot_seccomp_no_caps", "no_host_mounts_or_socket", "credentials_denied", "system_write_denied",
        "symlink_write_denied", "traversal_write_denied", "outbound_and_host_service_denied",
        "child_network_denied", "child_system_write_denied", "git_remote_denied",
    ];

    private static readonly string[] Build =
        ["exact_source_hashes", "javascript_syntax", "local_assets_linked", "source_integrity_unchanged"];

    private static readonly string[] Infrastructure =
        ["browser_sandbox_confirmed", "independent_driver_confirmed", "browser_closed", "asset_server_closed"];

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
        }
    }

    private static void Exact(JsonElement element, params string[] fields)
    {
        Require(element.ValueKind == JsonValueKind.Object && element.EnumerateObject().Count() == fields.Length &&
            element.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(fields));
    }

    private static bool All(JsonElement element, IEnumerable<string> fields, JsonValueKind kind) =>
        fields.All(name => element.GetProperty(name).ValueKind == kind);

    internal static NativeQualificationObservation Validate(NativeQualificationExecutionPlan plan,
        NativeQualificationExecutionReceipt receipt, string raw)
    {
        try
        {
            Require(raw.Length is >= 2 and <= PilotTransportRequest.ResponseByteLimit);
            using var doc = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 8 });
            var envelope = doc.RootElement;
            _ = CanonicalJson.Canonicalize(envelope);
            Exact(envelope, "executionPlanSha256", "claimReceiptSha256", "result");
            Require(envelope.GetProperty("executionPlanSha256").GetString() == plan.ExecutionPlanSha256 &&
                envelope.GetProperty("claimReceiptSha256").GetString() == receipt.ReceiptSha256);
            var result = envelope.GetProperty("result");
            Exact(result, "schemaVersion", "stage", "status", "attemptId", "engineId", "policySha256", "transportSha256",
                "configurationAudited", "attachClosed", "containerRemoved", "cleanupDebt", "archiveSha256", "observations",
                "reason", "executionEnabled", "runtimeQualified", "generatedArtifactVerified");
            var preflight = plan.Preflight;
            Require(result.GetProperty("schemaVersion").GetInt32() == 1 &&
                result.GetProperty("stage").GetString() == "AET-8-candidate-dispatch-lifecycle" &&
                result.GetProperty("attemptId").GetString() == preflight.AttemptId &&
                result.GetProperty("engineId").GetString() == preflight.EngineId &&
                result.GetProperty("policySha256").GetString() == preflight.PolicySha256 &&
                result.GetProperty("transportSha256").GetString() == preflight.TransportSha256 &&
                All(result, ["configurationAudited", "attachClosed", "containerRemoved"], JsonValueKind.True) &&
                All(result, ["cleanupDebt", "executionEnabled", "runtimeQualified", "generatedArtifactVerified"], JsonValueKind.False) &&
                result.GetProperty("reason").ValueKind == JsonValueKind.Null);
            var journal = result.GetProperty("archiveSha256").GetString();
            Require(Sha256Hex.IsValid(journal));
            var observed = result.GetProperty("observations");
            Exact(observed, "status", "passed", "completed", "required", "cases", "security", "build", "infrastructure",
                "executionEnabled", "runtimeQualified", "generatedArtifactVerified");
            Require(All(observed, ["executionEnabled", "runtimeQualified", "generatedArtifactVerified"], JsonValueKind.False));
            var security = observed.GetProperty("security");
            var build = observed.GetProperty("build");
            var infrastructure = observed.GetProperty("infrastructure");
            var cases = observed.GetProperty("cases");
            Exact(security, Security);
            Exact(build, Build);
            Exact(infrastructure, Infrastructure);
            Exact(cases, Cases);
            Require(All(security, Security, JsonValueKind.True) &&
                All(build, ["exact_source_hashes", "source_integrity_unchanged"], JsonValueKind.True) &&
                Build.All(name => build.GetProperty(name).ValueKind is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null));
            var passed = Cases.Count(name => cases.GetProperty(name).ValueKind == JsonValueKind.True);
            var completed = Cases.Count(name => cases.GetProperty(name).ValueKind is JsonValueKind.True or JsonValueKind.False);
            string status;
            if (new[] { "javascript_syntax", "local_assets_linked" }.Any(name =>
                build.GetProperty(name).ValueKind == JsonValueKind.False))
            {
                Require(All(infrastructure, Infrastructure, JsonValueKind.Null) && All(cases, Cases, JsonValueKind.Null));
                status = "BUILD_FAILED";
            }
            else
            {
                Require(All(build, Build, JsonValueKind.True) && All(infrastructure, Infrastructure, JsonValueKind.True) &&
                    completed == Cases.Length);
                status = passed == Cases.Length ? "CHECKS_PASSED_NOT_VERIFIED" : "TESTS_FAILED";
            }

            Require(result.GetProperty("status").GetString() == status && observed.GetProperty("status").GetString() == status &&
                observed.GetProperty("passed").GetInt32() == passed && observed.GetProperty("completed").GetInt32() == completed &&
                observed.GetProperty("required").GetInt32() == Cases.Length);
            var expected = preflight.ExpectedOutcome switch
            {
                NativeQualificationExpectedOutcome.ChecksPassedNotVerified => "CHECKS_PASSED_NOT_VERIFIED",
                NativeQualificationExpectedOutcome.BuildFailed => "BUILD_FAILED",
                NativeQualificationExpectedOutcome.TestsFailed => "TESTS_FAILED",
                _ => throw new DomainException(ErrorCode.InvalidInput),
            };
            return new(status, journal!, Sha256Hex.Of(raw).Value, passed, completed, Cases.Length, status == expected, raw);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
        }
    }
}

internal sealed record NativeQualificationExecutionResult(NativeQualificationExecutionReceipt Authorization,
    NativeQualificationObservation Observation, string CleanupReceiptSha256)
{
    public bool ExpectedOutcomeObserved => Observation.MatchesExpectedOutcome;
    public bool ProductionExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;
}
