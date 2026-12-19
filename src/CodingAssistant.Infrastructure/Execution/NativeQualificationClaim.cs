using System.Globalization;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

// A distinct rehearsal contract. This deliberately cannot represent authorization for
// an executable adapter. Never accept a preflight or rehearsal phrase as a launch grant.
internal sealed record NativeQualificationClaimPreview(NativeQualificationPlan Plan)
{
    internal const string ClaimVersion = "windows-static-web-qualification-claim-rehearsal-v1";
    public string Version => ClaimVersion;
    public string ClaimSha256 => CanonicalJson.Hash(new
    {
        Version,
        PlanSha256 = Plan.PlanSha256,
        Plan.RecoveryIdentitySha256,
        Plan.AttemptId,
    }).Value;
    public string Confirmation => "REHEARSE CLAIM ONLY " + Version + " " + ClaimSha256;
    public bool ExecutionEnabled => false;

    internal void RequireExact(NativeQualificationPlan current, string? confirmation)
    {
        Plan.RequireExact(current, Plan.Confirmation);
        if (confirmation != Confirmation)
        {
            throw new DomainException(ErrorCode.PilotAdmissionConfirmationRequired);
        }
    }
}

// Append-only host observation of a rehearsal claim, not a human execution approval.
// The independently durable obligation still fences cleanup if this observation disappears.
internal sealed record NativeQualificationClaimReceipt(string Version, string ProjectId, string PlanSha256,
    string ClaimSha256, string AdmissionId, string AttemptId, string RecoveryIdentitySha256,
    string HostBindingSha256, string ConfirmationSha256, string RecordedUtc)
{
    internal static NativeQualificationClaimReceipt Create(NativeQualificationClaimPreview preview, DateTimeOffset now) =>
        new(NativeQualificationClaimPreview.ClaimVersion, preview.Plan.Identity.ProjectId, preview.Plan.PlanSha256,
            preview.ClaimSha256, preview.Plan.AdmissionId, preview.Plan.AttemptId, preview.Plan.RecoveryIdentitySha256,
            preview.Plan.HostBindingSha256, Sha256Hex.Of(preview.Confirmation).Value,
            now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

    public string ReceiptSha256 => CanonicalJson.Hash(new
    {
        Version,
        ProjectId,
        PlanSha256,
        ClaimSha256,
        AdmissionId,
        AttemptId,
        RecoveryIdentitySha256,
        HostBindingSha256,
        ConfirmationSha256,
        RecordedUtc,
    }).Value;

    public bool ExecutionEnabled => false;
}
