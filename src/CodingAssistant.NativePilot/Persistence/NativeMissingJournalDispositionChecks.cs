using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>The pilot's checks on the stored disposition. The row itself stays with the database model.</summary>
internal static class NativeMissingJournalDispositionChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static NativeMissingJournalDisposition Capture(NativeMissingJournalPlan plan,
        NativeDispatchObligation obligation, string? confirmation, DateTimeOffset now)
    {
        plan.RequireIntact(obligation);
        if (confirmation != plan.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var result = NativeMissingJournalDisposition.Seal(obligation.AttemptId,
            JsonSerializer.Serialize(plan.Binding, Json), plan.ObservationJson, plan.ObserverBindingSha256,
            plan.PlanSha256, Sha256Hex.Of(confirmation!).Value, now);
        result.RequireIntact(obligation);
        return result;
    }

    internal static NativeMissingJournalPlan RequireIntact(this NativeMissingJournalDisposition saved,
        NativeDispatchObligation obligation)
    {
        try
        {
            var binding = JsonSerializer.Deserialize<NativeMissingJournalBinding>(saved.BindingJson, Json)
                ?? throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
            var plan = new NativeMissingJournalPlan(binding, saved.ObserverBindingSha256, saved.ObservationJson);
            plan.RequireIntact(obligation);
            if (saved.AttemptId != obligation.AttemptId || saved.BindingJson.Length > 16384 ||
                saved.BindingJson != JsonSerializer.Serialize(binding, Json) ||
                saved.PlanSha256 != plan.PlanSha256 ||
                saved.ConfirmationSha256 != Sha256Hex.Of(plan.Confirmation).Value || !saved.HasIntactHash)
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
