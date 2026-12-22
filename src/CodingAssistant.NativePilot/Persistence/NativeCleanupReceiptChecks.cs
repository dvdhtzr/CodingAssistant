using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>The pilot's checks on the stored cleanup receipt. The row itself stays with the database model.</summary>
internal static class NativeCleanupReceiptChecks
{
    internal static NativeCleanupReceipt Capture(NativeCleanupObservationRequest request,
        NativeCleanupObservation observation, string observerBindingSha256, DateTimeOffset now)
    {
        if (!Sha256Hex.IsValid(observerBindingSha256) || request.Validate(observation.ResponseJson) != observation)
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
        }

        return NativeCleanupReceipt.Seal(request.AttemptId, request.IdentitySha256, request.PayloadSha256,
            observerBindingSha256, observation.ContainerId, observation.JournalSha256,
            observation.ObservationSha256, observation.ResponseJson, now);
    }

    internal static void RequireIntact(this NativeCleanupReceipt receipt, NativeDispatchObligation obligation)
    {
        var request = NativeCleanupObservationRequest.Create(obligation);
        var observed = request.Validate(receipt.ResponseJson);
        if (obligation.State != NativeDispatchObligationState.Interrupted ||
            receipt.AttemptId != request.AttemptId || receipt.IdentitySha256 != request.IdentitySha256 ||
            receipt.RequestSha256 != request.PayloadSha256 || !Sha256Hex.IsValid(receipt.ObserverBindingSha256) ||
            receipt.ContainerId != observed.ContainerId || receipt.JournalSha256 != observed.JournalSha256 ||
            receipt.ObservationSha256 != observed.ObservationSha256 || !receipt.HasIntactHash)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }
    }
}
