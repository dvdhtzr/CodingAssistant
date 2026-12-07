using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Historical fixed-fixture capability evidence, not current generated runtime evidence or host attestation.
/// Only the fixed owner-local receipt inspection lane can obtain this record. No HTTP input or enrollment.</summary>
internal sealed record NativeDriverQualificationEvidence(string ReceiptName, string RawReceiptSha256,
    string ReceiptSha256, string RecordedAtUtc, string EvaluatorSha256, string DriverSha256, string GuestSha256,
    string ImageId, string RegistryDigest, string SeccompSha256, int FixturePidLimit)
{
    public string Version => "trusted-calculation-driver-binding-v1";
    public IReadOnlyList<string> HistoricallyQualifiedCapabilities =>
        ["FreshIsolatedSession", "NewBrowserProcessSamePrivateProfile"];
    public bool HostProvenanceEstablished => false;
    public bool CoverageAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;
}

internal static class NativeDriverQualification
{
    internal static async Task<NativeDriverQualificationEvidence> InspectAsync(AppDbContext context,
        NativeEvaluationBinderPins pins, string expectedEvaluatorSha256, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        if (context.Database.CurrentTransaction is not null)
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        using var lease = NativeOwnerLease.AcquireFor(context);
        var request = NativeEvaluationBinderRequest.PrepareInspection(pins);
        return await InspectUnderLeaseAsync(context, lease, request, pins, expectedEvaluatorSha256, cancellation);
    }

    internal static async Task<NativeDriverQualificationEvidence> InspectUnderLeaseAsync(AppDbContext context,
        NativeOwnerLease lease, NativeEvaluationBinderRequest request, NativeEvaluationBinderPins pins,
        string expectedEvaluatorSha256, CancellationToken cancellation)
    {
        lease.RequireFor(context);
        if (context.Database.CurrentTransaction is not null)
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }

        request.VerifyFiles();
        var expectedDriver = SourceDigest(pins.RepositoryRoot, "tools/m4/windows_aet8_pipe_driver.mjs");
        var evaluator = SourceDigest(pins.RepositoryRoot, "tools/m4/calculation_journal_contract.mjs");
        if (evaluator != expectedEvaluatorSha256)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        var raw = await NativePreviewJob.EvaluatePlanAsync(request, cancellation);
        lease.RequireFor(context);
        request.VerifyFiles();
        cancellation.ThrowIfCancellationRequested();
        return Parse(raw, pins.ReceiptName, pins.ReceiptSha256, evaluator, expectedDriver);
    }

    private static string SourceDigest(string root, string relative) =>
        Sha256Hex.Of(File.ReadAllText(Path.Combine(root, relative)).Replace("\r\n", "\n", StringComparison.Ordinal)).Value;

    // The fixed bridge independently checks all security, fixture and positive/negative observations,
    // current Docker metadata, guest payload and evaluator/driver source identities before returning.
    // This parser is only a strict wire validation; never invoke it on externally supplied attestations.
    internal static NativeDriverQualificationEvidence Parse(string raw, string receiptName, string rawReceiptSha256,
        string evaluatorSha256, string driverSha256)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            RequireFields(root, "status", "qualification", "executionEnabled", "runtimeQualified", "generatedArtifactVerified");
            if (Text(root, "status") != "TRUSTED_FIXTURE_BINDING_INSPECTED")
            {
                throw Invalid();
            }

            RequireFalse(root, "executionEnabled", "runtimeQualified", "generatedArtifactVerified");
            var item = root.GetProperty("qualification");
            RequireFields(item, "receiptSha256", "recordedAtUtc", "imageId", "registryDigest", "seccompSha256",
                "fixturePidLimit", "evaluatorSha256", "driverSha256", "guestSha256", "hostProvenanceEstablished",
                "runtimeQualified", "executionEnabled");
            RequireFalse(item, "hostProvenanceEstablished", "runtimeQualified", "executionEnabled");
            var evaluator = Digest(item, "evaluatorSha256");
            var driver = Digest(item, "driverSha256");
            var recorded = Text(item, "recordedAtUtc");
            var image = Text(item, "imageId");
            var registry = Text(item, "registryDigest");
            const string registryPrefix = "mcr.microsoft.com/playwright@sha256:";
            if (!Sha256Hex.IsValid(rawReceiptSha256) || evaluator != evaluatorSha256 || driver != driverSha256 ||
                !DateTimeOffset.TryParse(recorded, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out _) ||
                !image.StartsWith("sha256:", StringComparison.Ordinal) || !Sha256Hex.IsValid(image[7..]) ||
                !registry.StartsWith(registryPrefix, StringComparison.Ordinal) || !Sha256Hex.IsValid(registry[registryPrefix.Length..]) ||
                !item.GetProperty("fixturePidLimit").TryGetInt32(out var pidLimit) || pidLimit != 256)
            {
                throw Invalid();
            }

            return new(receiptName, rawReceiptSha256, Digest(item, "receiptSha256"), recorded, evaluator, driver,
                Digest(item, "guestSha256"), image, registry, Digest(item, "seccompSha256"), pidLimit);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw Invalid();
        }
    }

    private static void RequireFields(JsonElement item, params string[] fields)
    {
        if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != fields.Length ||
            !item.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(fields))
        {
            throw Invalid();
        }
    }

    private static void RequireFalse(JsonElement item, params string[] fields)
    {
        if (fields.Any(field => item.GetProperty(field).ValueKind != JsonValueKind.False))
        {
            throw Invalid();
        }
    }

    private static string Text(JsonElement item, string key) => item.GetProperty(key).GetString() ?? throw Invalid();

    private static string Digest(JsonElement item, string key)
    {
        var value = Text(item, key);
        return Sha256Hex.IsValid(value) ? value : throw Invalid();
    }

    private static DomainException Invalid() => new(ErrorCode.EvaluationBinderResponseInvalid);
}
