using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum NativeDispatchObligationState
{
    PossibleLaunch,
    Interrupted,
}

/// <summary>
/// Recovery identity retained independently of the project and admission. Capturing this identity
/// is not authorization to launch. No state asserts execution success or cleanup confirmation.
/// </summary>
public sealed class NativeDispatchObligation
{
    private NativeDispatchObligation()
    {
        AttemptId = AdmissionId = ProposalId = AuthorizationSha256 = ConsentSha256 = DescriptorSha256 =
            TransportSha256 = HistoricalBindingSha256 = HistoricalEvidenceSha256 = EngineId = PolicySha256 =
            ImageId = CandidateSha256 = ArchiveSha256 = JobName = IdentitySha256 = "";
    }

    public string AttemptId { get; private set; }
    public string AdmissionId { get; private set; }
    public string ProposalId { get; private set; }
    public string AuthorizationSha256 { get; private set; }
    public string ConsentSha256 { get; private set; }
    public string DescriptorSha256 { get; private set; }
    public string TransportSha256 { get; private set; }
    public string HistoricalBindingSha256 { get; private set; }
    public string HistoricalEvidenceSha256 { get; private set; }
    public string EngineId { get; private set; }
    public string PolicySha256 { get; private set; }
    public string ImageId { get; private set; }
    public string CandidateSha256 { get; private set; }
    public string ArchiveSha256 { get; private set; }
    public string JobName { get; private set; }
    public string IdentitySha256 { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }
    public DateTimeOffset UpdatedUtc { get; private set; }
    public NativeDispatchObligationState State { get; private set; } = NativeDispatchObligationState.PossibleLaunch;
    public bool ExecutionEnabled => false;
    public bool CleanupConfirmed => false;

    public static string JobNameFor(string attemptId) => @"Local\CodingAssistant-Pilot-" + HexId.Require(attemptId);

    // This is a data construction boundary, not an owner lease, authorization, or dispatch operation.
    // A future qualified host must commit it before a possible launch under exclusive native ownership.
    public static NativeDispatchObligation Capture(NativePilotAdmission admission, NativeExecutionProposal proposal,
        JsonElement history, DateTimeOffset now)
    {
        PilotQualificationEvidence.Validate(history);
        var identity = proposal.Identity;
        identity.RequireValid();
        var build = history.GetProperty("buildQualification");
        var policy = build.GetProperty("policy");
        using var descriptor = JsonDocument.Parse(admission.TransportJson);
        var selection = new PilotTransportSelection(admission.AttemptId, identity.AdmissionSha256, identity.CandidateSha256,
            identity.ArchiveSha256, history.GetProperty("dispatchEvidenceSha256").GetString()!,
            build.GetProperty("policySha256").GetString()!, policy.GetProperty("adapterSha256").GetString()!,
            identity.EvaluatorSha256, history.GetProperty("engineId").GetString()!, identity.SourceFingerprint,
            descriptor.RootElement.GetProperty("assetCount").GetInt32());
        var transport = PilotTransportPreview.Validate(admission.TransportJson, selection);
        var binding = new PilotConsentBinding(new ProjectId(identity.ProjectId), proposal.Id, proposal.AuthorizationSha256,
            admission.HistoricalBindingSha256, history.GetProperty("jobIoEvidenceSha256").GetString()!,
            identity.LineageSha256, identity.ReviewSha256, identity.ProfileSha256);
        var consent = PilotConsentPreview.Prepare(binding, selection, transport, history);
        if (proposal.State != NativeEvaluationProposalState.Proposed ||
            policy.GetProperty("evaluatorSha256").GetString() != identity.EvaluatorSha256 ||
            !admission.Matches(proposal, admission.RequestId, consent, transport))
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        var item = new NativeDispatchObligation
        {
            AttemptId = admission.AttemptId,
            AdmissionId = admission.Id,
            ProposalId = proposal.Id,
            AuthorizationSha256 = proposal.AuthorizationSha256,
            ConsentSha256 = admission.ConsentSha256,
            DescriptorSha256 = admission.DescriptorSha256,
            TransportSha256 = admission.TransportSha256,
            HistoricalBindingSha256 = admission.HistoricalBindingSha256,
            HistoricalEvidenceSha256 = admission.HistoricalEvidenceSha256,
            EngineId = selection.EngineId,
            PolicySha256 = selection.PolicySha256,
            ImageId = policy.GetProperty("imageId").GetString()!,
            CandidateSha256 = selection.CandidateSha256,
            ArchiveSha256 = selection.ArchiveSha256,
            JobName = JobNameFor(admission.AttemptId),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        item.IdentitySha256 = item.ComputeIdentity();
        item.RequireIntact();
        return item;
    }

    private string ComputeIdentity() => CanonicalJson.Hash(new
    {
        schemaVersion = 1,
        kind = "native-possible-launch-recovery-identity",
        AttemptId,
        AdmissionId,
        ProposalId,
        AuthorizationSha256,
        ConsentSha256,
        DescriptorSha256,
        TransportSha256,
        HistoricalBindingSha256,
        HistoricalEvidenceSha256,
        EngineId,
        PolicySha256,
        ImageId,
        CandidateSha256,
        ArchiveSha256,
        JobName,
    }).Value;

    // Recovery must remain possible after project deletion or runtime profile changes.
    public void RequireIntact()
    {
        if (!HexId.IsValid(AttemptId) || !HexId.IsValid(AdmissionId) || !HexId.IsValid(ProposalId) ||
            JobName != JobNameFor(AttemptId) || EngineId is not { Length: > 0 and <= 200 } ||
            EngineId.Any(char.IsControl) || !ImageId.StartsWith("sha256:", StringComparison.Ordinal) ||
            !Sha256Hex.IsValid(ImageId[7..]) ||
            !new[] { AuthorizationSha256, ConsentSha256, DescriptorSha256, TransportSha256,
                HistoricalBindingSha256, HistoricalEvidenceSha256, PolicySha256, CandidateSha256,
                ArchiveSha256 }.All(Sha256Hex.IsValid) || IdentitySha256 != ComputeIdentity())
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }
    }

    public void Interrupt(DateTimeOffset now)
    {
        if (State == NativeDispatchObligationState.PossibleLaunch)
        {
            State = NativeDispatchObligationState.Interrupted;
            UpdatedUtc = now;
        }
    }
}
