using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Permanent, mutually exclusive alternative to the archived-journal receipt.
/// Resource absence does not establish historical non-launch or runtime success.</summary>
internal sealed class NativeMissingJournalDisposition
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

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

    internal static NativeMissingJournalDisposition Capture(NativeMissingJournalPlan plan,
        NativeDispatchObligation obligation, string? confirmation, DateTimeOffset now)
    {
        plan.RequireIntact(obligation);
        if (confirmation != plan.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var result = new NativeMissingJournalDisposition
        {
            AttemptId = obligation.AttemptId,
            BindingJson = JsonSerializer.Serialize(plan.Binding, Json),
            ObservationJson = plan.ObservationJson,
            ObserverBindingSha256 = plan.ObserverBindingSha256,
            PlanSha256 = plan.PlanSha256,
            ConfirmationSha256 = Sha256Hex.Of(confirmation!).Value,
            RecordedUtc = now.ToUniversalTime(),
        };
        result.ReceiptSha256 = result.ComputeHash();
        result.RequireIntact(obligation);
        return result;
    }

    private string ComputeHash() => CanonicalJson.Hash(new
    {
        NativeMissingJournalPlan.Version,
        AttemptId,
        BindingJson,
        ObservationJson,
        ObserverBindingSha256,
        PlanSha256,
        ConfirmationSha256,
        RecordedUtc = RecordedUtc.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
    }).Value;

    internal NativeMissingJournalPlan RequireIntact(NativeDispatchObligation obligation)
    {
        try
        {
            var binding = JsonSerializer.Deserialize<NativeMissingJournalBinding>(BindingJson, Json)
                ?? throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            var plan = new NativeMissingJournalPlan(binding, ObserverBindingSha256, ObservationJson);
            plan.RequireIntact(obligation);
            if (AttemptId != obligation.AttemptId || BindingJson.Length > 16384 ||
                BindingJson != JsonSerializer.Serialize(binding, Json) ||
                PlanSha256 != plan.PlanSha256 || ConfirmationSha256 != Sha256Hex.Of(plan.Confirmation).Value ||
                ReceiptSha256 != ComputeHash())
            {
                throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            }

            return plan;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }
    }
}
