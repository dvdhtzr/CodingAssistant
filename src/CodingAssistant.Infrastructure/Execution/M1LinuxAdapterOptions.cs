namespace CodingAssistant.Infrastructure.Execution;

/// <summary>
/// Owner-configured pinned values for the Linux M1.12 rootless fixed-fixture adapter.
/// All six fields must be valid 64-character lowercase hex SHA-256 strings.
/// Leave any field absent or empty to disable the adapter; <see cref="DisabledM1PreviewSource"/>
/// remains registered and all M1 execution routes continue to return EXECUTION_UNAVAILABLE.
/// This configuration does not lift the second closed throw in M1IntentService.StartAsync
/// or any other production gate; it only enables plan preview and authorization.
/// </summary>
public sealed class M1LinuxAdapterOptions
{
    /// <summary>SHA-256 of the M1.12 rootless Docker image (without sha256: prefix).</summary>
    public string ImageId { get; init; } = "";

    /// <summary>SHA-256 of the evaluator Docker image (without sha256: prefix).</summary>
    public string EvaluatorImageId { get; init; } = "";

    /// <summary>SHA-256 of the pinned fixture bundle.</summary>
    public string FixtureSha256 { get; init; } = "";

    /// <summary>SHA-256 of the Docker manifest.</summary>
    public string ManifestSha256 { get; init; } = "";

    /// <summary>SHA-256 digest of the qwen3.5:4b model blob.</summary>
    public string ModelDigest { get; init; } = "";

    /// <summary>SHA-256 of the fixture source file (api/Program.cs in the disposable image).</summary>
    public string SourceSha256 { get; init; } = "";

    /// <summary>Returns true only when all six fields are valid 64-character lowercase hex strings.</summary>
    public bool IsComplete() =>
        IsValidSha256(ImageId) && IsValidSha256(EvaluatorImageId) &&
        IsValidSha256(FixtureSha256) && IsValidSha256(ManifestSha256) &&
        IsValidSha256(ModelDigest) && IsValidSha256(SourceSha256);

    private static bool IsValidSha256(string value) =>
        value.Length == 64 && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));
}
