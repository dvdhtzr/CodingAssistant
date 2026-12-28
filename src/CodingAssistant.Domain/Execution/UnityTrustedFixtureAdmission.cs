using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>
/// Metadata-only admission binding for the future Unity trusted-fixture qualification. It validates
/// the exact inputs that a separate owner-host procedure would need; it does not create a guest,
/// start Unity, fetch packages, or grant execution authority.
/// </summary>
public sealed record UnityTrustedFixtureAdmission(
    string PlanSha256,
    string SecurityAmendmentSha256,
    string RunbookSha256,
    string UnityVersion,
    string EditorImageDigest,
    string EditorExecutableSha256,
    string PlayerToolchainSha256,
    string BaseGuestImageDigest,
    string BaseGuestArchitecture,
    bool NonRootGuest,
    string EvaluatorImageDigest,
    string PackageCacheSha256,
    string PackageManifestSha256,
    string PackageLockSha256,
    string LicenseRecordSha256,
    string FixtureSha256,
    string ExpectedBehaviorManifestSha256,
    string HostPlatform,
    string DockerVersion,
    bool NetworkDisabled,
    bool HostMountsDisabled,
    bool PackageCacheOffline,
    RuntimeResourceCeilings ResourceCeilings,
    string AttemptId,
    string OwnerAuthorizationSha256,
    DateTimeOffset OwnerAuthorizedUtc,
    DateTimeOffset HostReadUtc)
{
    public const string ApprovedUnityVersion = "6000.7.1f1";
    public const string RequiredHostPlatform = "Windows";
    public const string RequiredArchitecture = "x86_64";

    public UnityTrustedFixtureAdmission Require()
    {
        RequireHash(PlanSha256);
        RequireHash(SecurityAmendmentSha256);
        RequireHash(RunbookSha256);
        RequireHash(EditorExecutableSha256);
        RequireHash(PlayerToolchainSha256);
        RequireHash(PackageCacheSha256);
        RequireHash(PackageManifestSha256);
        RequireHash(PackageLockSha256);
        RequireHash(LicenseRecordSha256);
        RequireHash(FixtureSha256);
        RequireHash(ExpectedBehaviorManifestSha256);
        RequireImageDigest(EditorImageDigest);
        RequireImageDigest(BaseGuestImageDigest);
        RequireImageDigest(EvaluatorImageDigest);

        if (UnityVersion != ApprovedUnityVersion || HostPlatform != RequiredHostPlatform ||
            BaseGuestArchitecture != RequiredArchitecture || !NonRootGuest || !NetworkDisabled ||
            !HostMountsDisabled || !PackageCacheOffline || !HexId.IsValid(AttemptId) ||
            !Sha256Hex.IsValid(OwnerAuthorizationSha256) || ResourceCeilings is null ||
            ResourceCeilings.MaxMemoryMib is < 1 or > 1_048_576 ||
            ResourceCeilings.MaxCpuSeconds is < 1 or > 86_400 ||
            ResourceCeilings.MaxProcesses is < 1 or > 4_096 ||
            ResourceCeilings.MaxWallSeconds is < 1 or > 604_800 ||
            string.IsNullOrWhiteSpace(DockerVersion) || DockerVersion.Length > 100 ||
            DockerVersion.Any(char.IsControl) || OwnerAuthorizedUtc > HostReadUtc)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    /// <summary>Stable identity for the exact future qualification inputs, not an execution token.</summary>
    public string BindingSha256() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-unity-trusted-fixture-admission-v1",
        PlanSha256,
        SecurityAmendmentSha256,
        RunbookSha256,
        UnityVersion,
        EditorImageDigest,
        EditorExecutableSha256,
        PlayerToolchainSha256,
        BaseGuestImageDigest,
        BaseGuestArchitecture,
        NonRootGuest,
        EvaluatorImageDigest,
        PackageCacheSha256,
        PackageManifestSha256,
        PackageLockSha256,
        LicenseRecordSha256,
        FixtureSha256,
        ExpectedBehaviorManifestSha256,
        HostPlatform,
        DockerVersion,
        NetworkDisabled,
        HostMountsDisabled,
        PackageCacheOffline,
        ResourceCeilings,
        AttemptId,
        OwnerAuthorizationSha256,
        OwnerAuthorizedUtc,
        HostReadUtc,
    }).Value;

    private static void RequireHash(string value)
    {
        if (!Sha256Hex.IsValid(value))
            throw new DomainException(ErrorCode.InvalidInput);
    }

    private static void RequireImageDigest(string value)
    {
        if (value is null || !value.StartsWith("sha256:", StringComparison.Ordinal) ||
            !Sha256Hex.IsValid(value[7..]))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }
}
