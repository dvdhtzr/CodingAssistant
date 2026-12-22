using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

// Distinct from ordinary cleanup: historical execution remains unknown.
internal sealed record NativeMissingJournalBinding(NativeEvaluationIdentity Identity,
    NativeQualificationSuccessorBinding Original, string FailedReviewId,
    NativeQualificationExecutionReceipt Authorization, string RecoveryIdentitySha256, string EngineId, string PolicySha256,
    string ImageId);

internal sealed record NativeMissingJournalPlan(NativeMissingJournalBinding Binding, string ObserverBindingSha256,
    string ObservationJson)
{
    internal const string Version = Persistence.NativeMissingJournalDisposition.Version;
    public string PlanSha256 => CanonicalJson.Hash(new
    {
        Version,
        Binding,
        ObserverBindingSha256,
        ObservationSha256 = Sha256Hex.Of(ObservationJson).Value,
    }).Value;

    public string Generation => CanonicalJson.Hash(new { Version, PlanSha256 }).Value[..HexId.Length];

    public string Confirmation => "RECOVER AND REVIEW QUALIFICATION " + PlanSha256;
    public bool HistoricalExecutionKnown => false;
    public bool ExecutionEnabled => false;

    internal void RequireIntact(NativeDispatchObligation obligation)
    {
        obligation.RequireIntact();
        var authorization = Binding.Authorization;
        Binding.Identity.RequireValid();
        if (obligation.State != NativeDispatchObligationState.Interrupted ||
            Binding.RecoveryIdentitySha256 != obligation.IdentitySha256 ||
            Binding.EngineId != obligation.EngineId || Binding.PolicySha256 != obligation.PolicySha256 ||
            Binding.ImageId != obligation.ImageId || Binding.Identity.ArchiveSha256 != obligation.ArchiveSha256 ||
            Binding.Identity.CandidateSha256 != obligation.CandidateSha256 ||
            Binding.Original.IdentitySha256 != CanonicalJson.Hash(Binding.Identity).Value ||
            Binding.Original.ProjectId != Binding.Identity.ProjectId ||
            Binding.Original.PredecessorAttemptId == obligation.AttemptId ||
            Binding.Original.Generation != NativeQualificationSuccessorPlan.GenerationFor(Binding.Identity, Binding.Original.PredecessorReviewId) ||
            !HexId.IsValid(Binding.FailedReviewId) || Binding.FailedReviewId == Binding.Original.PredecessorReviewId ||
            authorization.Version != NativeQualificationExecutionPlan.ExecutionVersion ||
            authorization.AttemptId != obligation.AttemptId || authorization.AdmissionId != obligation.AdmissionId ||
            authorization.ProjectId != Binding.Identity.ProjectId || authorization.RecoveryIdentitySha256 != obligation.IdentitySha256 ||
            !Sha256Hex.IsValid(authorization.ExecutionPlanSha256) || !Sha256Hex.IsValid(authorization.LaunchBindingSha256) ||
            authorization.ConfirmationSha256 != Sha256Hex.Of("AUTHORIZE QUALIFICATION RUN " + authorization.Version + " " + authorization.ExecutionPlanSha256).Value ||
            !Sha256Hex.IsValid(ObserverBindingSha256))
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        NativeMissingJournalRequest.Validate(obligation, ObservationJson);
    }
}

internal sealed class NativeMissingJournalPins(NativeCleanupObservationPins observer, string root, string scriptHash)
{
    internal const string ScriptPath = "tools/m4/v2_missing_journal_observation_bridge.mjs";
    internal NativeCleanupObservationPins Observer => observer;
    internal string Script => Path.Combine(root, ScriptPath);
    internal string BindingSha256 => CanonicalJson.Hash(new
    {
        NativeMissingJournalPlan.Version,
        observer.BindingSha256,
        Script,
        ScriptSha256 = scriptHash,
    }).Value;

    internal void VerifyFiles()
    {
        observer.VerifyFiles();
        EvaluationBinderPins.RequireFile(Script, scriptHash);
    }
}

internal static class NativeMissingJournalRequest
{
    internal static string Payload(NativeDispatchObligation obligation) =>
        NativeCleanupObservationRequest.Create(obligation).Payload.Replace(
            "\"inspect-exact-cleanup\"", "\"inspect-missing-journal\"", StringComparison.Ordinal);

    internal static void Validate(NativeDispatchObligation obligation, string raw)
    {
        try
        {
            if (raw.Length is < 2 or > 4096)
            {
                throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
            }

            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 3 });
            var value = document.RootElement;
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 11 ||
                value.GetProperty("schemaVersion").GetInt32() != 1 ||
                value.GetProperty("status").GetString() != "PILOT_MISSING_JOURNAL_RESOURCES_ABSENT" ||
                value.GetProperty("attemptId").GetString() != obligation.AttemptId ||
                value.GetProperty("engineId").GetString() != obligation.EngineId ||
                value.GetProperty("policySha256").GetString() != obligation.PolicySha256 ||
                value.GetProperty("imageId").GetString() != obligation.ImageId ||
                new[] { "journalAbsent", "resourcesAbsent" }.Any(key => value.GetProperty(key).ValueKind != JsonValueKind.True) ||
                new[] { "historicalExecutionKnown", "executionEnabled", "runtimeQualified" }.Any(key => value.GetProperty(key).ValueKind != JsonValueKind.False))
            {
                throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new DomainException(ErrorCode.PilotNativeCleanupResponseInvalid);
        }
    }
}
