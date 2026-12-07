using System.Globalization;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Independent additional pin; the 43-file historical closure is never rewritten.</summary>
internal sealed class NativeQualificationLaunchPins
{
    internal const string ScriptPath = "tools/m4/v2_qualification_dispatch_bridge.mjs";
    private readonly string _bridgeSha256;

    internal NativeQualificationLaunchPins(NativeQualificationPins preflight, string bridgeSha256)
    {
        Preflight = preflight;
        _bridgeSha256 = bridgeSha256;
        VerifyFiles();
    }

    internal NativeQualificationPins Preflight { get; }
    internal string Script => Path.Combine(Preflight.RepositoryRoot, ScriptPath);
    internal string BindingSha256 => CanonicalJson.Hash(new
    {
        Version = NativeQualificationExecutionPlan.ExecutionVersion,
        Preflight = Preflight.BindingSha256,
        Script,
        BridgeSha256 = _bridgeSha256,
    }).Value;

    internal void VerifyFiles()
    {
        Preflight.VerifyFiles();
        EvaluationBinderPins.RequireFile(Script, _bridgeSha256);
    }
}

internal sealed record NativeQualificationExecutionPlan(NativeQualificationPlan Preflight,
    string LaunchBindingSha256, string TransportRequestSha256)
{
    internal const string ExecutionVersion = "windows-static-web-generated-qualification-execution-v1";
    public string Version => ExecutionVersion;
    public string ExecutionPlanSha256 => CanonicalJson.Hash(new
    {
        Version,
        Preflight = Preflight.PlanSha256,
        LaunchBindingSha256,
        TransportRequestSha256,
    }).Value;
    public string Confirmation => "AUTHORIZE QUALIFICATION RUN " + Version + " " + ExecutionPlanSha256;
    public bool ProductionExecutionEnabled => false;
    public bool RuntimeQualified => false;
    public bool ProductAccepted => false;

    internal void RequireExact(NativeQualificationExecutionPlan current, string? confirmation)
    {
        if (this != current || ExecutionPlanSha256 != current.ExecutionPlanSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        if (confirmation != Confirmation)
        {
            throw new DomainException(ErrorCode.PilotAdmissionConfirmationRequired);
        }
    }
}

internal sealed record NativeQualificationExecutionReceipt(string Version, string ProjectId, string AttemptId,
    string AdmissionId, string ExecutionPlanSha256, string RecoveryIdentitySha256, string LaunchBindingSha256,
    string ConfirmationSha256, string RecordedUtc)
{
    internal static NativeQualificationExecutionReceipt Create(NativeQualificationExecutionPlan plan, DateTimeOffset now) =>
        new(plan.Version, plan.Preflight.Identity.ProjectId, plan.Preflight.AttemptId, plan.Preflight.AdmissionId,
            plan.ExecutionPlanSha256, plan.Preflight.RecoveryIdentitySha256, plan.LaunchBindingSha256,
            Sha256Hex.Of(plan.Confirmation).Value, now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    public string ReceiptSha256 => CanonicalJson.Hash(new
    {
        Version,
        ProjectId,
        AttemptId,
        AdmissionId,
        ExecutionPlanSha256,
        RecoveryIdentitySha256,
        LaunchBindingSha256,
        ConfirmationSha256,
        RecordedUtc,
    }).Value;
}

// Never reconstruct a launch capability from a persisted or rehearsal receipt.
// The trusted owner coordinator retains this one-use in-memory capability after commit.
internal sealed class NativeQualificationDispatchClaim(NativeQualificationExecutionReceipt receipt,
    CodingAssistant.Domain.Execution.NativeDispatchObligation obligation)
{
    private int _consumed;
    internal NativeQualificationExecutionReceipt Receipt { get; } = receipt;
    internal CodingAssistant.Domain.Execution.NativeDispatchObligation Obligation { get; } = obligation;

    internal void Consume()
    {
        if (Interlocked.Exchange(ref _consumed, 1) != 0)
        {
            throw new DomainException(ErrorCode.PilotAdmissionAttemptReused);
        }
    }
}
