using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

public sealed partial class EfNativeEvaluationLedger
{
    // The caller retains the native owner lease and performs the real read-only transport
    // observation before this transaction. No process, durable launch claim or grant is made.
    internal async Task<NativeQualificationPlan> ReadQualificationPlanAsync(NativeOwnerLease lease, ProjectId project,
        string proposalId, string admissionId, NativeQualificationExpectedOutcome expectedOutcome,
        NativeQualificationPins pins, INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        _ = HexId.Require(admissionId);
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        if (!Enum.IsDefined(expectedOutcome))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        await using var context = await AdmissionContexts.CreateDbContextAsync(cancellation);
        lease.RequireFor(context);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var captured = await CaptureQualificationPlanAsync(context, lease, project, proposalId, admissionId,
            expectedOutcome, pins, pilotEvidence, cancellation);
        await transaction.CommitAsync(cancellation);
        return captured.Plan;
    }

    private async Task<(NativeQualificationPlan Plan, NativeDispatchObligation Recovery)> CaptureQualificationPlanAsync(
        AppDbContext context, NativeOwnerLease lease, ProjectId project, string proposalId, string admissionId,
        NativeQualificationExpectedOutcome expectedOutcome, NativeQualificationPins pins,
        INativePilotEvidenceReader pilotEvidence, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lease.RequireFor(context);
        if (context.Database.CurrentTransaction is null || !Enum.IsDefined(expectedOutcome))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        pins.VerifyFiles();
        var (proposal, review) = await FindProposalAsync(context, project, proposalId, cancellation);
        var admission = await context.NativePilotAdmissions.SingleOrDefaultAsync(a => a.Id == admissionId &&
            a.ProposalId == proposalId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        var captured = await ReadAdmissionAsync(context, proposal, review, admission.AttemptId, pilotEvidence, cancellation);
        await RequireCleanupClearAsync(context, cancellation);
        await RequireReservedAttemptAsync(context, admission.AttemptId, cancellation);
        var identity = proposal.Identity;
        var profile = RuntimeProfiles.Find("static-web");
        if (!Sha256Hex.IsValid(identity.CoverageAuthoritySha256) ||
            profile is not { QualificationStatus: "QUALIFIED", ExecutableViaRegistry: false } ||
            !admission.Matches(proposal, admission.RequestId, captured.Consent, captured.Transport) ||
            await context.NativeDispatchObligations.AnyAsync(o => o.AttemptId == admission.AttemptId, cancellation))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var source = await EfEngineeringVerificationReader.ReadAsync(context, project, identity.RunId, cancellation);
        source.State.RequireBinding();
        if (!source.LatestSource || source.LineageSha256 != identity.LineageSha256 ||
            source.State.SourceFingerprint() != identity.SourceFingerprint ||
            source.State.Run.PlanSha256 != identity.PlanSha256)
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        var policy = captured.HistoricalSummary.GetProperty("buildQualification").GetProperty("policy");
        var registryDigest = policy.GetProperty("registryDigest").GetString()!;
        // The historical registry describes its pin as an image digest, not a named
        // registry manifest reference. Require the exact local image or manifest digest;
        // the current pinned policy independently binds BOTH values in the plan.
        if (profile.ToolchainImageDigest is null || profile.EvaluatorImageDigest is null ||
            profile.ToolchainImageDigest != profile.EvaluatorImageDigest ||
            (policy.GetProperty("imageId").GetString() != profile.ToolchainImageDigest &&
                registryDigest != "mcr.microsoft.com/playwright@" + profile.ToolchainImageDigest))
        {
            throw new DomainException(ErrorCode.EvaluationRuntimeUnqualified);
        }

        // Reconstruct the future recovery identity as data only. Never commit a possible-launch
        // obligation here: no executable adapter or exact owner attempt authorization exists yet.
        var recovery = NativeDispatchObligation.Capture(admission, proposal, captured.HistoricalSummary, AdmissionClock.GetUtcNow());
        var database = context.Database.GetDbConnection().DataSource;
        var hostBinding = CanonicalJson.Hash(new { pins.BindingSha256, DatabasePath = Path.GetFullPath(database) }).Value;
        var plan = new NativeQualificationPlan(identity, source.State.Run.PlanRevision, proposal.Id, admission.Id,
            admission.AttemptId, proposal.AuthorizationSha256, admission.ConsentSha256, admission.DescriptorSha256,
            admission.TransportSha256, admission.HistoricalBindingSha256, admission.HistoricalEvidenceSha256,
            recovery.EngineId, recovery.ImageId, registryDigest, recovery.PolicySha256,
            policy.GetProperty("adapterSha256").GetString()!, policy.GetProperty("seccompSha256").GetString()!,
            hostBinding, recovery.IdentitySha256, expectedOutcome);
        pins.VerifyFiles();
        lease.RequireFor(context);
        cancellation.ThrowIfCancellationRequested();
        return (plan, recovery);
    }
}
