using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>Normalized smoke-only report. Parsing is not proof of runner identity, cleanup, qualification or execution authority.</summary>
public sealed class SourceSmokeResult
{
    public const string Sandbox = "DISABLED_CONTAINER_ONLY";

    private static readonly string[] RequiredChecks =
    [
        "exact_source_hashes", "non_root", "no_host_mounts", "root_write_denied", "network_denied",
        "javascript_syntax", "local_assets_linked", "browser_rendered", "source_integrity_unchanged",
    ];

    private static readonly string[] ContainmentChecks =
    [
        "exact_source_hashes", "non_root", "no_host_mounts", "root_write_denied", "network_denied",
        "source_integrity_unchanged",
    ];

    private static readonly string[] CoreFields =
    [
        "status", "generatedArtifactVerified", "independentFunctionalVerification", "browserSandbox",
        "passed", "required", "containerRemoved", "reason", "checks",
    ];

    private static readonly string[] MetadataFields =
    [
        "schemaVersion", "kind", "recordedAtUtc", "imageTag", "imageId", "archiveSha256", "sourceSha256",
        "sourceFiles", "modelInvoked", "dockerNetwork", "hostMounts", "runtimeProfileQualified",
    ];

    // Never pass arbitrary child-process error text through the report.
    private static readonly HashSet<string> SafeBlockedReasons = new(StringComparer.Ordinal)
    {
        "LOCAL_WINDOWS_DOCKER_ONLY", "EXPLICIT_ZIP_REQUIRED", "ZIP_IS_NOT_REGULAR_FILE", "ZIP_SIZE_INVALID",
        "ZIP_TRUNCATED", "ZIP_INVALID_UTF8", "ZIP_CENTRAL_DIRECTORY_MISSING", "ZIP_MULTIDISK_NOT_ALLOWED",
        "ZIP_MANIFEST_INVALID", "ZIP_ENTRY_INVALID", "ZIP_ENTRY_UNSUPPORTED", "ZIP_NONREGULAR_ENTRY",
        "ZIP_UNSAFE_OR_DUPLICATE_PATH", "ZIP_HEADER_MISMATCH", "ZIP_PAYLOAD_OUT_OF_BOUNDS",
        "ZIP_DECOMPRESSION_FAILED", "ZIP_CHECKSUM_FAILED", "ZIP_TOTAL_SOURCE_EXCEEDED", "ZIP_SOURCE_INVALID",
        "ZIP_ENTRYPOINT_OR_DIRECTORY_INVALID", "INVALID_DOCKER_ID", "DOCKER_CONTEXT_UNAVAILABLE",
        "DOCKER_NAME_COLLISION", "GUEST_SOURCE_INTEGRITY_FAILURE", "DOCKER_GUEST_TIMEOUT",
        "GUEST_REPORT_INVALID", "GUEST_REPORT_SCHEMA_INVALID", "CONTAINMENT_CHECK_FAILED",
        "CONTAINER_OWNERSHIP_MISMATCH", "CONTAINER_CLEANUP_UNCONFIRMED", "SMOKE_BLOCKED",
    };

    private SourceSmokeResult(string status, int passed, bool removed, string? reason, Dictionary<string, bool> checks)
    {
        Status = status;
        Passed = passed;
        ContainerRemoved = removed;
        Reason = reason;
        Checks = new ReadOnlyDictionary<string, bool>(checks);
    }

    public string Status { get; }

    public int Passed { get; }

    public int Required => RequiredChecks.Length;

    public bool ContainerRemoved { get; }

    public string BrowserSandbox => Sandbox;

    public string? Reason { get; }

    public IReadOnlyDictionary<string, bool> Checks { get; }

    public bool Verified => false;

    public static SourceSmokeResult Parse(string? raw)
    {
        if (raw is null || raw.Length is < 2 or > 16000)
        {
            return Invalid();
        }

        try
        {
            using var doc = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Invalid();
            }

            var names = root.EnumerateObject().Select(p => p.Name).ToArray();
            var fullMetadata = names.Length == CoreFields.Length + MetadataFields.Length;
            var expected = fullMetadata ? CoreFields.Concat(MetadataFields) : CoreFields;
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
                !names.OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(n => n, StringComparer.Ordinal)))
            {
                return Invalid();
            }

            var status = root.GetProperty("status").GetString();
            var cleaned = root.GetProperty("containerRemoved").GetBoolean();
            var passed = root.GetProperty("passed").GetInt32();
            var required = root.GetProperty("required").GetInt32();
            var reason = root.GetProperty("reason").GetString();
            if (status is not ("BLOCKED" or "SMOKE_TEST_FAILED" or "SMOKE_PASS_NOT_VERIFIED") ||
                root.GetProperty("generatedArtifactVerified").GetBoolean() ||
                root.GetProperty("independentFunctionalVerification").GetBoolean() ||
                root.GetProperty("browserSandbox").GetString() != Sandbox ||
                required != RequiredChecks.Length || passed < 0 || passed > required ||
                (fullMetadata && !ValidMetadata(root, status)))
            {
                return Invalid();
            }

            var checks = new Dictionary<string, bool>(StringComparer.Ordinal);
            var values = root.GetProperty("checks");
            if (values.ValueKind == JsonValueKind.Object)
            {
                foreach (var item in values.EnumerateObject())
                {
                    if (!RequiredChecks.Contains(item.Name, StringComparer.Ordinal) ||
                        !checks.TryAdd(item.Name, item.Value.GetBoolean()))
                    {
                        return Invalid();
                    }
                }

                if (checks.Count != required || checks.Values.Count(v => v) != passed)
                {
                    return Invalid();
                }
            }
            else if (values.ValueKind != JsonValueKind.Null || passed != 0)
            {
                return Invalid();
            }

            if (status == "BLOCKED")
            {
                // Preserve known bounded failure codes only. Do not repeat arbitrary diagnostics.
                return new SourceSmokeResult(status, passed, cleaned,
                    reason is not null && SafeBlockedReasons.Contains(reason) ? reason : "RUNNER_BLOCKED", checks);
            }

            if (!cleaned || checks.Count != required || !ContainmentChecks.All(key => checks[key]))
            {
                return Invalid();
            }

            if (status == "SMOKE_PASS_NOT_VERIFIED")
            {
                return passed == required && reason is null
                    ? new SourceSmokeResult(status, passed, true, null, checks)
                    : Invalid();
            }

            return passed < required && reason == "SOURCE_SMOKE_CHECKS_FAILED"
                ? new SourceSmokeResult(status, passed, true, reason, checks)
                : Invalid();
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return Invalid();
        }
    }

    /// <summary>Normalize only after comparing the full report with separately supplied host observations.
    /// The caller is responsible for obtaining those observations from a qualified trusted boundary.</summary>
    public static SourceSmokeResult ParseBound(string? raw, SourceSmokePins pins, bool cleanupConfirmed, int exitCode)
    {
        var result = Parse(raw);
        if (result.Status == "BLOCKED" || !cleanupConfirmed || pins is not { Valid: true } ||
            (result.Status == "SMOKE_PASS_NOT_VERIFIED" ? exitCode != 0 : exitCode != 2))
        {
            return Invalid();
        }

        try
        {
            using var doc = JsonDocument.Parse(raw!);
            var root = doc.RootElement;
            if (root.GetProperty("imageId").GetString() != pins.ImageId ||
                root.GetProperty("archiveSha256").GetString() != pins.ArchiveSha256 ||
                root.GetProperty("sourceSha256").GetString() != pins.RunnerSourceSha256 ||
                root.GetProperty("sourceFiles").GetInt32() != pins.SourceFiles)
            {
                return Invalid();
            }

            return result;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return Invalid();
        }
    }

    public string ToWireJson() => JsonSerializer.Serialize(new
    {
        status = Status,
        generatedArtifactVerified = false,
        independentFunctionalVerification = false,
        browserSandbox = BrowserSandbox,
        passed = Passed,
        required = Required,
        containerRemoved = ContainerRemoved,
        reason = Reason,
        checks = Checks.Count == 0 ? null : Checks,
    });

    private static bool ValidMetadata(JsonElement root, string status)
    {
        var image = root.GetProperty("imageId").GetString();
        var archive = root.GetProperty("archiveSha256").GetString();
        var source = root.GetProperty("sourceSha256").GetString();
        var tag = root.GetProperty("imageTag").GetString();
        var files = root.GetProperty("sourceFiles").GetInt32();
        if (root.GetProperty("schemaVersion").GetInt32() != 1 ||
            root.GetProperty("kind").GetString() != "OWNER_INVOKED_DOCKER_SOURCE_SMOKE" ||
            !DateTimeOffset.TryParse(root.GetProperty("recordedAtUtc").GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _) ||
            tag is not { Length: > 0 and <= 200 } || tag.Any(char.IsControl) ||
            root.GetProperty("modelInvoked").GetBoolean() ||
            root.GetProperty("runtimeProfileQualified").GetBoolean() ||
            root.GetProperty("dockerNetwork").GetString() != "none" ||
            root.GetProperty("hostMounts").GetInt32() != 0 ||
            files is < 0 or > 100 ||
            (image is not null && (!image.StartsWith("sha256:", StringComparison.Ordinal) || !Sha256Hex.IsValid(image[7..]))) ||
            (archive is not null && !Sha256Hex.IsValid(archive)) ||
            (source is not null && !Sha256Hex.IsValid(source)))
        {
            return false;
        }

        // A full non-blocked report must identify the observed image and source. Matching these
        // against independent host observations is a later adapter/binder responsibility.
        return status == "BLOCKED" || (image is not null && archive is not null && source is not null && files > 0);
    }

    private static SourceSmokeResult Invalid() => new("BLOCKED", 0, false, "RUNNER_RESPONSE_INVALID", new Dictionary<string, bool>());
}
