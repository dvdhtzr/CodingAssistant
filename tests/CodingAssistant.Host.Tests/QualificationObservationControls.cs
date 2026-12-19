using System.Text.Json.Nodes;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // Parser controls only, never persisted or used as an executable claim.
    private static void VerifyQualificationObservationControls(NativeQualificationExecutionPlan plan)
    {
        var receipt = NativeQualificationExecutionReceipt.Create(plan, DateTimeOffset.UtcNow);
        var positive = new JsonObject
        {
            ["executionPlanSha256"] = plan.ExecutionPlanSha256,
            ["claimReceiptSha256"] = receipt.ReceiptSha256,
            ["result"] = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["stage"] = "AET-8-candidate-dispatch-lifecycle",
                ["status"] = "CHECKS_PASSED_NOT_VERIFIED",
                ["attemptId"] = plan.Preflight.AttemptId,
                ["engineId"] = plan.Preflight.EngineId,
                ["policySha256"] = plan.Preflight.PolicySha256,
                ["transportSha256"] = plan.Preflight.TransportSha256,
                ["configurationAudited"] = true,
                ["attachClosed"] = true,
                ["containerRemoved"] = true,
                ["cleanupDebt"] = false,
                ["archiveSha256"] = Sha256Hex.Of("fixture journal").Value,
                ["reason"] = null,
                ["executionEnabled"] = false,
                ["runtimeQualified"] = false,
                ["generatedArtifactVerified"] = false,
                ["observations"] = new JsonObject
                {
                    ["status"] = "CHECKS_PASSED_NOT_VERIFIED",
                    ["passed"] = 7,
                    ["completed"] = 7,
                    ["required"] = 7,
                    ["cases"] = Booleans("mouse_2_plus_3_equals_5", "keyboard_12_5_divided_by_2", "decimal_0_1_plus_0_2",
                        "backspace_and_divide_by_zero", "back_and_history_recall", "history_survives_page_reload",
                        "history_survives_browser_restart"),
                    ["security"] = Booleans("nonroot_seccomp_no_caps", "no_host_mounts_or_socket", "credentials_denied",
                        "system_write_denied", "symlink_write_denied", "traversal_write_denied", "outbound_and_host_service_denied",
                        "child_network_denied", "child_system_write_denied", "git_remote_denied"),
                    ["build"] = Booleans("exact_source_hashes", "javascript_syntax", "local_assets_linked", "source_integrity_unchanged"),
                    ["infrastructure"] = Booleans("browser_sandbox_confirmed", "independent_driver_confirmed", "browser_closed", "asset_server_closed"),
                    ["executionEnabled"] = false,
                    ["runtimeQualified"] = false,
                    ["generatedArtifactVerified"] = false,
                },
            },
        };
        static JsonObject Booleans(params string[] names)
        {
            var value = new JsonObject();
            foreach (var name in names)
            {
                value[name] = true;
            }

            return value;
        }

        var parsed = NativeQualificationObservation.Validate(plan, receipt, positive.ToJsonString());
        Assert.True(parsed.MatchesExpectedOutcome);
        Assert.Equal(7, parsed.Passed);
        var negative = positive.DeepClone().AsObject();
        var observations = negative["result"]!["observations"]!;
        observations["cases"]!["history_survives_browser_restart"] = false;
        observations["passed"] = 6;
        observations["status"] = "TESTS_FAILED";
        negative["result"]!["status"] = "TESTS_FAILED";
        var failed = NativeQualificationObservation.Validate(plan, receipt, negative.ToJsonString());
        Assert.Equal("TESTS_FAILED", failed.Status);
        Assert.False(failed.MatchesExpectedOutcome);
        var buildFailure = positive.DeepClone().AsObject();
        var buildObservations = buildFailure["result"]!["observations"]!;
        buildObservations["build"]!["javascript_syntax"] = false;
        foreach (var group in new[] { "cases", "infrastructure" })
        {
            var values = buildObservations[group]!.AsObject();
            foreach (var name in values.Select(pair => pair.Key).ToArray())
            {
                values[name] = null;
            }
        }

        buildObservations["passed"] = 0;
        buildObservations["completed"] = 0;
        buildObservations["status"] = "BUILD_FAILED";
        buildFailure["result"]!["status"] = "BUILD_FAILED";
        Assert.Equal("BUILD_FAILED", NativeQualificationObservation.Validate(plan, receipt, buildFailure.ToJsonString()).Status);

        foreach (var mutate in new Action<JsonObject>[]
        {
            value => value["claimReceiptSha256"] = new string('0', 64),
            value => value["result"]!["transportSha256"] = new string('0', 64),
            value => value["result"]!["status"] = "VERIFIED",
            value => value["result"]!["cleanupDebt"] = true,
            value => value["result"]!["observations"]!["security"]!["child_network_denied"] = false,
            value => value["result"]!["observations"]!["cases"]!["history_survives_browser_restart"] = false,
            value => value["result"]!["observations"]!["infrastructure"]!["browser_sandbox_confirmed"] = false,
        })
        {
            var forged = positive.DeepClone().AsObject();
            mutate(forged);
            Assert.Throws<DomainException>(() => NativeQualificationObservation.Validate(plan, receipt, forged.ToJsonString()));
        }
    }
}
