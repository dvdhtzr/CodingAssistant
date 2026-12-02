using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Tests.Shared;

// Synthetic model-free summary; never actual qualification evidence.
internal static class PilotQualificationFixture
{
    internal static string Hash(string value) => Sha256Hex.Of(value).Value;

    private static JsonObject Hashes(params string[] names)
    {
        var result = new JsonObject();
        foreach (var name in names)
        {
            result[name] = Hash(name);
        }

        return result;
    }

    private static JsonObject Attempts(int first, params string[] names)
    {
        var result = new JsonObject();
        foreach (var name in names)
        {
            var item = Hashes("archiveSha256", "receiptSha256");
            item["attemptId"] = first.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);
            item["archiveSha256"] = Hash("archive" + first);
            item["receiptSha256"] = Hash("receipt" + first);
            result[name] = item;
            first++;
        }

        return result;
    }

    private static JsonObject Policy() => new()
    {
        ["schemaVersion"] = 1,
        ["policyId"] = "static-web-calculation-journal-windows-qualification-v1",
        ["contractId"] = "calculation-journal-v1",
        ["imageId"] = "sha256:" + Hash("image"),
        ["registryDigest"] = "mcr.microsoft.com/playwright@sha256:" + Hash("registry"),
        ["adapterSha256"] = Hash("old adapter"),
        ["evaluatorSha256"] = Hash("evaluator"),
        ["seccompSha256"] = Hash("seccomp"),
        ["environmentSha256"] = Hash("environment"),
        ["pidLimit"] = 256,
        ["memoryBytes"] = 2147483648L,
        ["nanoCpus"] = 2000000000L,
        ["shmBytes"] = 268435456,
        ["scratchBytes"] = 268435456,
        ["guestDeadlineSeconds"] = 145,
        ["hostDeadlineSeconds"] = 180,
        ["user"] = "1000:1000",
        ["network"] = "none",
        ["ipc"] = "private",
        ["rootReadOnly"] = true,
        ["capabilities"] = "none",
        ["noNewPrivileges"] = true,
        ["init"] = true,
        ["autoRemove"] = false,
        ["hostMounts"] = 0,
        ["entrypoint"] = "node",
        ["entryFlag"] = "--run-fixed-candidate-fixture",
    };

    private static void Chain(JsonObject report, string prior, string member, string digest, string? wirePrior = null)
    {
        var pair = new JsonObject
        {
            [wirePrior ?? prior] = report[prior]!.DeepClone(),
            [member] = report[member]!.DeepClone(),
        };
        // Synthetic fixture values are ASCII; canonical v2 and legacy sorted wire bytes agree here.
        report[digest] = Sha256Hex.Of(CanonicalJson.Canonicalize(JsonSerializer.SerializeToElement(pair))).Value;
    }

    internal static void Rechain(JsonObject report)
    {
        Chain(report, "evidenceSha256", "boundary", "completeEvidenceSha256", "priorEvidenceSha256");
        Chain(report, "completeEvidenceSha256", "buildQualification", "qualifiedEvidenceSha256", "priorEvidenceSha256");
        Chain(report, "qualifiedEvidenceSha256", "dispatchQualification", "dispatchEvidenceSha256");
        Chain(report, "dispatchEvidenceSha256", "jobQualification", "jobEvidenceSha256");
        Chain(report, "jobEvidenceSha256", "jobIoQualification", "jobIoEvidenceSha256");
    }

    private static void Copy(JsonObject from, JsonObject to, params string[] names)
    {
        foreach (var name in names)
        {
            to[name] = from[name]!.DeepClone();
        }
    }

    internal static JsonObject Report()
    {
        var policy = Policy();
        var newPolicy = Policy();
        newPolicy["adapterSha256"] = Hash("new adapter");
        var boundary = Hashes("policySha256", "adapterSha256", "archiveSha256", "receiptSha256");
        boundary["attemptId"] = 6.ToString("x32", System.Globalization.CultureInfo.InvariantCulture);
        var build = Hashes("buildSha256", "receiptSha256");
        build["policySha256"] = Hash(newPolicy.ToJsonString());
        build["policy"] = newPolicy;
        build["attempts"] = Attempts(7, "build-working", "build-broken", "build-spoof",
            "build-missing-asset", "build-invalid-syntax");
        var dispatch = Hashes("nodeSha256", "dockerSha256", "moduleClosureSha256", "interruptionReceiptSha256");
        dispatch["policySha256"] = build["policySha256"]!.DeepClone();
        dispatch["adapterSha256"] = newPolicy["adapterSha256"]!.DeepClone();
        dispatch["attempts"] = Attempts(12, "working", "cancel", "crash");
        var job = Hashes("jobReceiptSha256", "normalReceiptSha256", "recoveryReceiptSha256",
            "modulePinsSha256", "historicalInspectorSha256", "historicalOwnerAssemblySha256",
            "historicalHarnessAssemblySha256");
        Copy(dispatch, job, "policySha256", "adapterSha256", "nodeSha256", "dockerSha256");
        job["attempts"] = Attempts(15, "build-working", "build-spoof", "build-missing-asset", "crash");
        var io = Hashes("bridgeSha256", "fixedReceiptSha256", "interruptionReceiptSha256",
            "historicalInspectorSha256", "fixedOwnerAssemblySha256", "fixedHarnessAssemblySha256",
            "interruptionOwnerAssemblySha256", "interruptionHarnessAssemblySha256");
        Copy(job, io, "policySha256", "adapterSha256", "nodeSha256", "dockerSha256", "modulePinsSha256");
        io["attempts"] = Attempts(19, "build-working", "build-spoof", "build-missing-asset", "cancellation", "crash");
        var report = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["status"] = "PILOT_JOB_IO_EVIDENCE_BOUND",
            ["engineId"] = "fixture-engine",
            ["policySha256"] = Hash(policy.ToJsonString()),
            ["policy"] = policy,
            ["attempts"] = Attempts(1, "working", "broken", "spoof", "cancel", "crash"),
            ["evidenceSha256"] = Hash("base receipt evidence"),
            ["hostProvenanceEstablished"] = false,
            ["runtimeQualified"] = false,
            ["executionEnabled"] = false,
            ["generatedArtifactVerified"] = false,
            ["boundary"] = boundary,
            ["buildQualification"] = build,
            ["dispatchQualification"] = dispatch,
            ["jobQualification"] = job,
            ["jobIoQualification"] = io,
        };
        Rechain(report);
        return report;
    }

}
