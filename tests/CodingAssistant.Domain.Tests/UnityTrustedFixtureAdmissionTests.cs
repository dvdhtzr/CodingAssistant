using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class UnityTrustedFixtureAdmissionTests
{
    private static readonly DateTimeOffset Authorized = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Read = Authorized.AddMinutes(1);

    [Fact]
    public void Exact_owner_host_inputs_are_valid_and_have_a_stable_binding()
    {
        var admission = Valid();

        Assert.Same(admission, admission.Require());
        Assert.Matches("^[0-9a-f]{64}$", admission.BindingSha256());
        Assert.Equal(admission.BindingSha256(), (admission with { }).BindingSha256());
    }

    [Theory]
    [InlineData("6000.0.1f1")]
    [InlineData("latest")]
    [InlineData("6000.7.1f1-preview")]
    public void Only_the_approved_stable_Unity_version_is_admitted(string version)
    {
        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => (Valid() with { UnityVersion = version }).Require()).Error);
    }

    [Fact]
    public void Offline_and_isolation_controls_are_mandatory()
    {
        foreach (var changed in new[]
        {
            Valid() with { NetworkDisabled = false },
            Valid() with { HostMountsDisabled = false },
            Valid() with { PackageCacheOffline = false },
            Valid() with { NonRootGuest = false },
            Valid() with { BaseGuestArchitecture = "arm64" },
        })
        {
            Assert.Equal(ErrorCode.InvalidInput,
                Assert.Throws<DomainException>(() => changed.Require()).Error);
        }
    }

    [Fact]
    public void Every_immutable_input_is_bound_by_the_admission_digest()
    {
        var admission = Valid();
        var digests = new HashSet<string>(StringComparer.Ordinal) { admission.BindingSha256() };

        foreach (var changed in new[]
        {
            admission with { FixtureSha256 = Hash("other fixture") },
            admission with { PackageLockSha256 = Hash("other lock") },
            admission with { EvaluatorImageDigest = Image("other evaluator") },
            admission with { OwnerAuthorizationSha256 = Hash("other approval") },
            admission with { AttemptId = HexId.New() },
        })
        {
            Assert.True(digests.Add(changed.BindingSha256()));
        }
    }

    [Fact]
    public void Owner_approval_must_precede_host_readback()
    {
        var late = Valid() with { OwnerAuthorizedUtc = Read.AddTicks(1) };

        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => late.Require()).Error);
    }

    [Fact]
    public void Tags_and_missing_hashes_are_not_immutable_pins()
    {
        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => (Valid() with { EditorImageDigest = "unity:6000.7.1f1" }).Require()).Error);
        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => (Valid() with { FixtureSha256 = "" }).Require()).Error);
    }

    private static UnityTrustedFixtureAdmission Valid() => new(
        Hash("U7 plan"), Hash("U7 security amendment"), Hash("U8 runbook"),
        UnityTrustedFixtureAdmission.ApprovedUnityVersion,
        Image("Unity editor"), Hash("Unity executable"), Hash("player toolchain"), Image("base guest"),
        UnityTrustedFixtureAdmission.RequiredArchitecture, true, Image("evaluator"),
        Hash("offline package cache"), Hash("package manifest"), Hash("package lock"), Hash("license record"),
        Hash("hand written fixture"), Hash("expected behavior"), UnityTrustedFixtureAdmission.RequiredHostPlatform,
        "29.10.2", true, true, true, new RuntimeResourceCeilings(4_096, 3_600, 512, 7_200), HexId.New(),
        Hash("owner authorization"), Authorized, Read);

    private static string Hash(string value) => Sha256Hex.Of(value).Value;
    private static string Image(string value) => "sha256:" + Hash(value);
}
