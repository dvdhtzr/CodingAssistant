using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Permanent cleanup-only receipt. Structural validation is not provenance:
/// only the owner-local independent observation coordinator may supply production evidence.</summary>
internal sealed class NativeCleanupReceipt
{
    private NativeCleanupReceipt()
    {
        AttemptId = IdentitySha256 = RequestSha256 = ObserverBindingSha256 = ContainerId =
            JournalSha256 = ObservationSha256 = ResponseJson = ReceiptSha256 = "";
    }

    public string AttemptId { get; private set; }
    public string IdentitySha256 { get; private set; }
    public string RequestSha256 { get; private set; }
    public string ObserverBindingSha256 { get; private set; }
    public string ContainerId { get; private set; }
    public string JournalSha256 { get; private set; }
    public string ObservationSha256 { get; private set; }
    public string ResponseJson { get; private set; }
    public string ReceiptSha256 { get; private set; }
    public DateTimeOffset RecordedUtc { get; private set; }

    internal static NativeCleanupReceipt Capture(NativeCleanupObservationRequest request,
        NativeCleanupObservation observation, string observerBindingSha256, DateTimeOffset now)
    {
        if (!Sha256Hex.IsValid(observerBindingSha256) || request.Validate(observation.ResponseJson) != observation)
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
        }

        var receipt = new NativeCleanupReceipt
        {
            AttemptId = request.AttemptId,
            IdentitySha256 = request.IdentitySha256,
            RequestSha256 = request.PayloadSha256,
            ObserverBindingSha256 = observerBindingSha256,
            ContainerId = observation.ContainerId,
            JournalSha256 = observation.JournalSha256,
            ObservationSha256 = observation.ObservationSha256,
            ResponseJson = observation.ResponseJson,
            RecordedUtc = now.ToUniversalTime(),
        };
        receipt.ReceiptSha256 = receipt.ComputeHash();
        return receipt;
    }

    private string ComputeHash() => CanonicalJson.Hash(new
    {
        schemaVersion = 1,
        kind = "native-independent-cleanup-confirmation",
        AttemptId,
        IdentitySha256,
        RequestSha256,
        ObserverBindingSha256,
        ContainerId,
        JournalSha256,
        ObservationSha256,
        RecordedUtc = RecordedUtc.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
    }).Value;

    internal void RequireIntact(NativeDispatchObligation obligation)
    {
        var request = NativeCleanupObservationRequest.Create(obligation);
        var observed = request.Validate(ResponseJson);
        if (obligation.State != NativeDispatchObligationState.Interrupted ||
            AttemptId != request.AttemptId || IdentitySha256 != request.IdentitySha256 ||
            RequestSha256 != request.PayloadSha256 || !Sha256Hex.IsValid(ObserverBindingSha256) ||
            ContainerId != observed.ContainerId || JournalSha256 != observed.JournalSha256 ||
            ObservationSha256 != observed.ObservationSha256 || ReceiptSha256 != ComputeHash())
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }
    }

    internal bool Matches(NativeCleanupReceipt candidate) =>
        AttemptId == candidate.AttemptId && IdentitySha256 == candidate.IdentitySha256 &&
        RequestSha256 == candidate.RequestSha256 && ObserverBindingSha256 == candidate.ObserverBindingSha256 &&
        ObservationSha256 == candidate.ObservationSha256 && ResponseJson == candidate.ResponseJson;
}
