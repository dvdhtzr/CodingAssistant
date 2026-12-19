using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>
/// Validates the complete legacy inspector summary, not the underlying ten receipts.
/// A successful check is historical evidence only; it cannot establish host provenance or authorize execution.
/// </summary>
public static class PilotQualificationEvidence
{
    public static void Validate(JsonElement evidence)
    {
        try
        {
            Require(evidence.ValueKind == JsonValueKind.Object && evidence.GetRawText().Length <= 90000);
            // Reject duplicate keys even inside otherwise unrecognized nested values.
            _ = CanonicalJson.Canonicalize(evidence);
            Exact(evidence, "schemaVersion", "status", "engineId", "policySha256", "policy", "attempts",
                "evidenceSha256", "hostProvenanceEstablished", "runtimeQualified", "executionEnabled",
                "generatedArtifactVerified", "boundary", "completeEvidenceSha256", "buildQualification",
                "qualifiedEvidenceSha256", "dispatchQualification", "dispatchEvidenceSha256",
                "jobQualification", "jobEvidenceSha256", "jobIoQualification", "jobIoEvidenceSha256");
            Require(evidence.GetProperty("schemaVersion").GetInt32() == 1 &&
                String(evidence, "status") == "PILOT_JOB_IO_EVIDENCE_BOUND" &&
                !string.IsNullOrWhiteSpace(String(evidence, "engineId")));
            Require(new[] { "hostProvenanceEstablished", "runtimeQualified", "executionEnabled",
                "generatedArtifactVerified" }.All(k => evidence.GetProperty(k).ValueKind == JsonValueKind.False));
            Digests(evidence, "policySha256", "evidenceSha256", "completeEvidenceSha256",
                "qualifiedEvidenceSha256", "dispatchEvidenceSha256", "jobEvidenceSha256", "jobIoEvidenceSha256");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            Group(evidence.GetProperty("attempts"), ids, "working", "broken", "spoof", "cancel", "crash");
            Attempt(evidence.GetProperty("boundary"), ids, true);
            var original = evidence.GetProperty("policy");
            Policy(original, String(evidence, "policySha256"));

            var build = evidence.GetProperty("buildQualification");
            Exact(build, "policySha256", "policy", "buildSha256", "attempts", "receiptSha256");
            Digests(build, "policySha256", "buildSha256", "receiptSha256");
            var upgraded = build.GetProperty("policy");
            Policy(upgraded, String(build, "policySha256"));
            Require(String(build, "policySha256") != String(evidence, "policySha256") &&
                String(upgraded, "adapterSha256") != String(original, "adapterSha256") &&
                original.EnumerateObject().All(p => p.Name == "adapterSha256" ||
                    p.Value.GetRawText() == upgraded.GetProperty(p.Name).GetRawText()));
            Group(build.GetProperty("attempts"), ids, "build-working", "build-broken", "build-spoof",
                "build-missing-asset", "build-invalid-syntax");

            var dispatch = evidence.GetProperty("dispatchQualification");
            Stage(dispatch, "policySha256", "adapterSha256", "nodeSha256", "dockerSha256",
                "moduleClosureSha256", "interruptionReceiptSha256");
            Same(build, dispatch, "policySha256");
            Same(upgraded, dispatch, "adapterSha256");
            Group(dispatch.GetProperty("attempts"), ids, "working", "cancel", "crash");

            var job = evidence.GetProperty("jobQualification");
            Stage(job, "policySha256", "adapterSha256", "nodeSha256", "dockerSha256", "jobReceiptSha256",
                "normalReceiptSha256", "recoveryReceiptSha256", "modulePinsSha256", "historicalInspectorSha256",
                "historicalOwnerAssemblySha256", "historicalHarnessAssemblySha256");
            Same(dispatch, job, "policySha256", "adapterSha256", "nodeSha256", "dockerSha256");
            Group(job.GetProperty("attempts"), ids, "build-working", "build-spoof", "build-missing-asset", "crash");

            var io = evidence.GetProperty("jobIoQualification");
            Stage(io, "policySha256", "adapterSha256", "nodeSha256", "dockerSha256", "bridgeSha256",
                "fixedReceiptSha256", "interruptionReceiptSha256", "modulePinsSha256", "historicalInspectorSha256",
                "fixedOwnerAssemblySha256", "fixedHarnessAssemblySha256", "interruptionOwnerAssemblySha256",
                "interruptionHarnessAssemblySha256");
            Same(job, io, "policySha256", "adapterSha256", "nodeSha256", "dockerSha256", "modulePinsSha256");
            Require(String(io, "fixedReceiptSha256") != String(io, "interruptionReceiptSha256"));
            Group(io.GetProperty("attempts"), ids, "build-working", "build-spoof", "build-missing-asset",
                "cancellation", "crash");
            Require(ids.Count == 23);

            // Legacy JS uses sorted keys for the chains, but the policy digest uses its original wire order.
            // The base evidence digest covers underlying receipts not present in this summary.
            Chain(evidence, "evidenceSha256", "boundary", "completeEvidenceSha256", "priorEvidenceSha256");
            Chain(evidence, "completeEvidenceSha256", "buildQualification", "qualifiedEvidenceSha256",
                "priorEvidenceSha256");
            Chain(evidence, "qualifiedEvidenceSha256", "dispatchQualification", "dispatchEvidenceSha256");
            Chain(evidence, "dispatchEvidenceSha256", "jobQualification", "jobEvidenceSha256");
            Chain(evidence, "jobEvidenceSha256", "jobIoQualification", "jobIoEvidenceSha256");
        }
        catch (DomainException exception) when (exception.Error == ErrorCode.InvalidInput)
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException or ArgumentException)
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }
    }

    private static void Policy(JsonElement policy, string digest)
    {
        Exact(policy, "schemaVersion", "policyId", "contractId", "imageId", "registryDigest", "adapterSha256",
            "evaluatorSha256", "seccompSha256", "environmentSha256", "pidLimit", "memoryBytes", "nanoCpus",
            "shmBytes", "scratchBytes", "guestDeadlineSeconds", "hostDeadlineSeconds", "user", "network", "ipc",
            "rootReadOnly", "capabilities", "noNewPrivileges", "init", "autoRemove", "hostMounts", "entrypoint",
            "entryFlag");
        Digests(policy, "adapterSha256", "evaluatorSha256", "seccompSha256", "environmentSha256");
        Require(Sha256Hex.Of(policy.GetRawText()).Value == digest &&
            PrefixedDigest(String(policy, "imageId"), "sha256:") &&
            PrefixedDigest(String(policy, "registryDigest"), "mcr.microsoft.com/playwright@sha256:") &&
            policy.GetProperty("schemaVersion").GetInt32() == 1 &&
            String(policy, "policyId") == "static-web-calculation-journal-windows-qualification-v1" &&
            String(policy, "contractId") == "calculation-journal-v1" &&
            String(policy, "network") == "none" && policy.GetProperty("hostMounts").GetInt32() == 0 &&
            String(policy, "ipc") == "private" && String(policy, "capabilities") == "none" &&
            String(policy, "user") == "1000:1000" && String(policy, "entrypoint") == "node" &&
            String(policy, "entryFlag") == "--run-fixed-candidate-fixture" &&
            policy.GetProperty("pidLimit").GetInt32() == 256 &&
            policy.GetProperty("memoryBytes").GetInt64() == 2147483648L &&
            policy.GetProperty("nanoCpus").GetInt64() == 2000000000L &&
            policy.GetProperty("shmBytes").GetInt64() == 268435456L &&
            policy.GetProperty("scratchBytes").GetInt64() == 268435456L &&
            policy.GetProperty("guestDeadlineSeconds").GetInt32() == 145 &&
            policy.GetProperty("hostDeadlineSeconds").GetInt32() == 180 &&
            policy.GetProperty("rootReadOnly").GetBoolean() && policy.GetProperty("noNewPrivileges").GetBoolean() &&
            policy.GetProperty("init").GetBoolean() && !policy.GetProperty("autoRemove").GetBoolean());
    }

    private static bool PrefixedDigest(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.Ordinal) && Sha256Hex.IsValid(value[prefix.Length..]);

    private static void Group(JsonElement group, HashSet<string> ids, params string[] names)
    {
        Exact(group, names);
        foreach (var property in group.EnumerateObject())
        {
            Attempt(property.Value, ids, false);
        }
    }

    private static void Attempt(JsonElement item, HashSet<string> ids, bool boundary)
    {
        if (boundary)
        {
            Exact(item, "attemptId", "archiveSha256", "receiptSha256", "policySha256", "adapterSha256");
            Digests(item, "policySha256", "adapterSha256");
        }
        else
        {
            Exact(item, "attemptId", "archiveSha256", "receiptSha256");
        }

        Digests(item, "archiveSha256", "receiptSha256");
        var id = String(item, "attemptId");
        Require(HexId.IsValid(id) && ids.Add(id));
    }

    private static void Stage(JsonElement item, params string[] hashes)
    {
        Exact(item, [.. hashes, "attempts"]);
        Digests(item, hashes);
    }

    private static void Same(JsonElement first, JsonElement second, params string[] keys) =>
        Require(keys.All(k => String(first, k) == String(second, k)));

    private static void Exact(JsonElement item, params string[] names) =>
        Require(item.ValueKind == JsonValueKind.Object && item.EnumerateObject().Count() == names.Length &&
            item.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(names));

    private static void Digests(JsonElement item, params string[] keys) =>
        Require(keys.All(k => Sha256Hex.IsValid(String(item, k))));

    private static string String(JsonElement item, string key) =>
        item.GetProperty(key).GetString() ?? throw new DomainException(ErrorCode.PilotHostResponseInvalid);

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }
    }

    private static void Chain(JsonElement evidence, string prior, string member, string digest, string? wirePrior = null)
    {
        // All chain member names and values have already been restricted to ASCII identifiers/digests.
        // Preserve the legacy inspector's raw-leaf hashing rather than substituting v2 binding hashes.
        var left = JsonSerializer.Serialize(wirePrior ?? prior) + ":" + WireSorted(evidence.GetProperty(prior));
        var right = JsonSerializer.Serialize(member) + ":" + WireSorted(evidence.GetProperty(member));
        var raw = string.CompareOrdinal(wirePrior ?? prior, member) < 0
            ? "{" + left + "," + right + "}"
            : "{" + right + "," + left + "}";
        Require(Sha256Hex.Of(raw).Value == String(evidence, digest));
    }

    private static string WireSorted(JsonElement item) => item.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", item.EnumerateObject()
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => JsonSerializer.Serialize(p.Name) + ":" + WireSorted(p.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(",", item.EnumerateArray().Select(WireSorted)) + "]",
        _ => item.GetRawText(),
    };
}
