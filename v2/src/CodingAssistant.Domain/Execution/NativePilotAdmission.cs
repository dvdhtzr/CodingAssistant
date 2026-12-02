using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum NativePilotAdmissionState
{
    Prepared,
    Revoked,
    Interrupted,
}

/// <summary>Durable preparation only: no execution authority, native launch or cleanup attestation.</summary>
public sealed class NativePilotAdmission
{
    private NativePilotAdmission()
    {
        Id = ProposalId = RequestId = AttemptId = ConsentSha256 = DescriptorSha256 = TransportSha256 = TransportJson = HistoricalBindingSha256 = HistoricalEvidenceSha256 = "";
    }

    private NativePilotAdmission(NativeExecutionProposal proposal, string requestId, PilotConsentPreview consent,
        PilotTransportPreview transport, DateTimeOffset now) : this()
    {
        Id = HexId.New();
        ProposalId = proposal.Id;
        RequestId = requestId;
        AttemptId = transport.Selection.AttemptId;
        ConsentSha256 = consent.ConsentSha256;
        DescriptorSha256 = transport.DescriptorSha256;
        TransportSha256 = transport.TransportSha256;
        TransportJson = transport.DescriptorJson;
        HistoricalBindingSha256 = consent.Binding.PilotBindingSha256;
        HistoricalEvidenceSha256 = consent.Binding.CompleteHistoricalEvidenceSha256;
        CreatedUtc = UpdatedUtc = now;
    }

    public string Id { get; private set; }
    public string ProposalId { get; private set; }
    public string RequestId { get; private set; }
    public string AttemptId { get; private set; }
    public string ConsentSha256 { get; private set; }
    public string DescriptorSha256 { get; private set; }
    public string TransportSha256 { get; private set; }
    public string TransportJson { get; private set; }
    public string HistoricalBindingSha256 { get; private set; }
    public string HistoricalEvidenceSha256 { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }
    public DateTimeOffset UpdatedUtc { get; private set; }
    public NativePilotAdmissionState State { get; private set; } = NativePilotAdmissionState.Prepared;
    public bool ExecutionEnabled => false;
    public bool RuntimeQualified => false;

    public static NativePilotAdmission Prepare(NativeExecutionProposal proposal, string requestId,
        PilotConsentPreview consent, PilotTransportPreview transport, DateTimeOffset now)
    {
        _ = HexId.Require(requestId);
        if (proposal.State != NativeEvaluationProposalState.Proposed ||
            consent.Binding.ProposalId != proposal.Id || consent.Binding.AuthorizationSha256 != proposal.AuthorizationSha256 ||
            consent.Binding.ProjectId.Value != proposal.Identity.ProjectId)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        return new NativePilotAdmission(proposal, requestId, consent, transport, now);
    }

    public bool Matches(NativeExecutionProposal proposal, string requestId, PilotConsentPreview consent,
        PilotTransportPreview transport) =>
        State == NativePilotAdmissionState.Prepared && ProposalId == proposal.Id && RequestId == requestId &&
        AttemptId == transport.Selection.AttemptId && ConsentSha256 == consent.ConsentSha256 &&
        DescriptorSha256 == transport.DescriptorSha256 && TransportSha256 == transport.TransportSha256 &&
        TransportJson == transport.DescriptorJson && DescriptorSha256 == Sha256Hex.Of(TransportJson).Value &&
        HistoricalBindingSha256 == consent.Binding.PilotBindingSha256 &&
        HistoricalEvidenceSha256 == consent.Binding.CompleteHistoricalEvidenceSha256;

    public void Revoke(DateTimeOffset now) => Terminate(NativePilotAdmissionState.Revoked, now);

    public void Interrupt(DateTimeOffset now) => Terminate(NativePilotAdmissionState.Interrupted, now);

    private void Terminate(NativePilotAdmissionState state, DateTimeOffset now)
    {
        if (State == NativePilotAdmissionState.Prepared)
        {
            State = state;
            UpdatedUtc = now;
        }
    }
}
