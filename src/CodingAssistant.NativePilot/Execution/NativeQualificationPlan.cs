using System.Security.Cryptography;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

// Deliberately separate from production executable policy. This is a reviewable, exact
// preflight contract, not an execution grant or a persisted owner approval.
internal enum NativeQualificationExpectedOutcome
{
    ChecksPassedNotVerified,
    BuildFailed,
    TestsFailed,
}

internal sealed record NativeQualificationPlan(
    NativeEvaluationIdentity Identity, int ImplementationPlanRevision, string ProposalId, string AdmissionId,
    string AttemptId, string AuthorizationSha256, string ConsentSha256, string DescriptorSha256,
    string TransportSha256, string HistoricalBindingSha256, string HistoricalEvidenceSha256,
    string EngineId, string ImageId, string RegistryDigest, string PolicySha256, string AdapterSha256,
    string SeccompSha256, string HostBindingSha256, string RecoveryIdentitySha256,
    NativeQualificationExpectedOutcome ExpectedOutcome)
{
    public const string PlanVersion = "windows-static-web-generated-qualification-preflight-v1";
    public string Version => PlanVersion;
    public string PlanSha256 => CanonicalJson.Hash(new
    {
        Version,
        Identity,
        ImplementationPlanRevision,
        ProposalId,
        AdmissionId,
        AttemptId,
        AuthorizationSha256,
        ConsentSha256,
        DescriptorSha256,
        TransportSha256,
        HistoricalBindingSha256,
        HistoricalEvidenceSha256,
        EngineId,
        ImageId,
        RegistryDigest,
        PolicySha256,
        AdapterSha256,
        SeccompSha256,
        HostBindingSha256,
        RecoveryIdentitySha256,
        ExpectedOutcome,
    }).Value;
    public string Confirmation => "QUALIFY ONLY " + Version + " " + PlanSha256;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;
    public bool AdapterLaunchAvailable => false;

    // A confirmation must name this exact recaptured plan, not the general proposal or
    // a prior admission. Even a matching phrase grants nothing in the preflight implementation.
    internal void RequireExact(NativeQualificationPlan current, string? confirmation)
    {
        if (this != current || PlanSha256 != current.PlanSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        if (confirmation != Confirmation)
        {
            throw new DomainException(ErrorCode.PilotAdmissionConfirmationRequired);
        }
    }
}

// All pins derive from the original immutable binder root and binaries. Cleanup is an
// independent fixed-operation closure, not a generic command or a qualification launcher.
internal sealed class NativeQualificationPins
{
    private readonly NativeEvaluationBinderRequest _binder;
    private readonly PilotInspectorBinding _pilot;
    private readonly NativeActiveCleanupPins _cleanup;
    private readonly string _assembly;
    private readonly string _assemblySha256;
    // Storage and evidence readers live in Infrastructure, so its file is pinned with the pilot's own.
    private readonly string _infrastructure;
    private readonly string _infrastructureSha256;

    internal NativeQualificationPins(NativeEvaluationBinderRequest binder, PilotInspectorBinding pilot,
        NativeActiveCleanupPins cleanup)
    {
        _binder = binder;
        _pilot = pilot;
        _cleanup = cleanup;
        (_assembly, _assemblySha256) = PinAssembly(typeof(NativeQualificationPins));
        (_infrastructure, _infrastructureSha256) = PinAssembly(typeof(Persistence.AppDbContext));
        VerifyFiles();
    }

    internal string RepositoryRoot => _binder.RepositoryRoot;
    internal string NodeExecutable => _binder.NodeExecutable;
    internal string NodeSha256 => _binder.NodeSha256;
    internal string DockerExecutable => _binder.DockerExecutable;
    internal string DockerSha256 => _binder.DockerSha256;
    internal NativeActiveCleanupPins Cleanup => _cleanup;

    internal string BindingSha256 => CanonicalJson.Hash(new
    {
        Version = NativeQualificationPlan.PlanVersion,
        Binder = _binder.PinBindingSha256,
        Pilot = _pilot.PinBindingSha256,
        Cleanup = _cleanup.BindingSha256,
        AssemblyPath = _assembly,
        AssemblySha256 = _assemblySha256,
        InfrastructurePath = _infrastructure,
        InfrastructureSha256 = _infrastructureSha256,
    }).Value;

    internal void VerifyFiles()
    {
        _binder.VerifyFiles();
        _pilot.VerifyFiles();
        _cleanup.VerifyFiles();
        EvaluationBinderPins.RequireFile(_assembly, _assemblySha256);
        EvaluationBinderPins.RequireFile(_infrastructure, _infrastructureSha256);
    }

    private static (string Path, string Sha256) PinAssembly(Type member)
    {
        var path = member.Assembly.Location;
        if (!Path.IsPathFullyQualified(path))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceRequired);
        }

        using var file = File.OpenRead(path);
        return (path, Convert.ToHexStringLower(SHA256.HashData(file)));
    }
}
