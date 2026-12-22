using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Permanent, mutually exclusive alternative to the archived-journal receipt.
/// Resource absence does not establish historical non-launch or runtime success.</summary>
internal sealed class NativeMissingJournalDisposition
{
    internal const string Version = "native-qualification-missing-journal-v1";

    private NativeMissingJournalDisposition()
    {
        AttemptId = BindingJson = ObservationJson = ObserverBindingSha256 = PlanSha256 = ConfirmationSha256 = ReceiptSha256 = "";
    }

    public string AttemptId { get; private set; }
    public string BindingJson { get; private set; }
    public string ObservationJson { get; private set; }
    public string ObserverBindingSha256 { get; private set; }
    public string PlanSha256 { get; private set; }
    public string ConfirmationSha256 { get; private set; }
    public string ReceiptSha256 { get; private set; }
    public DateTimeOffset RecordedUtc { get; private set; }

    /// <summary>Seals values that the pilot has already checked. It checks nothing itself.</summary>
    internal static NativeMissingJournalDisposition Seal(string attemptId, string bindingJson, string observationJson,
        string observerBindingSha256, string planSha256, string confirmationSha256, DateTimeOffset now)
    {
        var result = new NativeMissingJournalDisposition
        {
            AttemptId = attemptId,
            BindingJson = bindingJson,
            ObservationJson = observationJson,
            ObserverBindingSha256 = observerBindingSha256,
            PlanSha256 = planSha256,
            ConfirmationSha256 = confirmationSha256,
            RecordedUtc = now.ToUniversalTime(),
        };
        result.ReceiptSha256 = result.ComputeHash();
        return result;
    }

    internal bool HasIntactHash => ReceiptSha256 == ComputeHash();

    private string ComputeHash() => CanonicalJson.Hash(new
    {
        Version,
        AttemptId,
        BindingJson,
        ObservationJson,
        ObserverBindingSha256,
        PlanSha256,
        ConfirmationSha256,
        RecordedUtc = RecordedUtc.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
    }).Value;
}
