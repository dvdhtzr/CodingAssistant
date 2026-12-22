using CodingAssistant.Domain.Primitives;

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

    /// <summary>Seals values that the pilot has already checked. It checks nothing itself.</summary>
    internal static NativeCleanupReceipt Seal(string attemptId, string identitySha256, string requestSha256,
        string observerBindingSha256, string containerId, string journalSha256, string observationSha256,
        string responseJson, DateTimeOffset now)
    {
        var receipt = new NativeCleanupReceipt
        {
            AttemptId = attemptId,
            IdentitySha256 = identitySha256,
            RequestSha256 = requestSha256,
            ObserverBindingSha256 = observerBindingSha256,
            ContainerId = containerId,
            JournalSha256 = journalSha256,
            ObservationSha256 = observationSha256,
            ResponseJson = responseJson,
            RecordedUtc = now.ToUniversalTime(),
        };
        receipt.ReceiptSha256 = receipt.ComputeHash();
        return receipt;
    }

    internal bool HasIntactHash => ReceiptSha256 == ComputeHash();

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

    internal bool Matches(NativeCleanupReceipt candidate) =>
        AttemptId == candidate.AttemptId && IdentitySha256 == candidate.IdentitySha256 &&
        RequestSha256 == candidate.RequestSha256 && ObserverBindingSha256 == candidate.ObserverBindingSha256 &&
        ObservationSha256 == candidate.ObservationSha256 && ResponseJson == candidate.ResponseJson;
}
