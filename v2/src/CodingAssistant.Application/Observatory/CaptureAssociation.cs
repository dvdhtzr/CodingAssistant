using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

/// <summary>Durable metadata correlation, not proof of byte equality, permission or source verification.</summary>
public sealed record CaptureRoundEvidence(string LeaseId, long RoundSequence, long LeaseSequence,
    long ProviderSequence, long? ConsultationSequence);

/// <summary>Resolves only exact host-observed SE rounds. Missing, contradictory or excessive evidence
/// is unavailable. Production capture must also bind actual in-memory content at its source.</summary>
public sealed class CaptureAssociation(IObservatoryHistoryReader history)
{
    private const int MaxRows = 200;

    public async Task<CaptureRoundEvidence?> ResolveAsync(CaptureIdentity identity, string leaseId,
        CancellationToken cancellation, bool requireQualified = false, string? expectedProviderOutcome = null,
        AtlasInspection? expectedInspection = null)
    {
        identity.Validate();
        if (!HexId.IsValid(leaseId))
        {
            return null;
        }

        var rows = await history.ReadAsync(identity.ProjectId, identity.InvocationId, long.MaxValue, 0, MaxRows + 1, cancellation);
        if (rows.Count is 0 or > MaxRows)
        {
            return null;
        }

        try
        {
            var stages = new List<(ActivityEvent Row, string Stage, int Attempt, string? Lease, string? Outcome, int? Status, int? Ordinal)>();
            long previous = 0;
            bool? qualifiedRound = null;
            foreach (var row in rows)
            {
                if (row.Sequence <= previous || row.ProjectId != identity.ProjectId ||
                    row.ReferenceId != identity.InvocationId || row.ReferenceType != "ObservatoryInvocation" ||
                    row.Kind != "ObservatoryInvocationObserved" || row.Origin != ActivityOrigin.HostObservation ||
                    row.Actor != ActivityActor.SoftwareEngineer)
                {
                    return null;
                }

                previous = row.Sequence;
                using var document = JsonDocument.Parse(row.PayloadJson);
                var payload = document.RootElement;
                if (payload.GetProperty("schemaVersion").GetInt32() != 1)
                {
                    return null;
                }

                if (payload.GetProperty("round").GetInt32() != identity.Round)
                {
                    continue;
                }

                var stage = payload.GetProperty("stage").GetString() ?? "";
                var qualified = payload.TryGetProperty("qualifiedProtocol", out var mode) && mode.ValueKind == JsonValueKind.True;
                if (qualifiedRound is { } expected && expected != qualified)
                {
                    return null;
                }

                qualifiedRound = qualified;
                var attempt = payload.GetProperty("attempt").GetInt32();
                if (attempt is < 1 or > 3)
                {
                    return null;
                }

                string? lease = payload.TryGetProperty("leaseId", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
                string? outcome = null;
                int? status = null;
                int? ordinal = null;
                if (stage == "ProviderObserved")
                {
                    var provider = payload.GetProperty("provider");
                    outcome = provider.GetProperty("outcome").GetString();
                    status = provider.GetProperty("httpStatus").ValueKind == JsonValueKind.Number
                        ? provider.GetProperty("httpStatus").GetInt32() : null;
                }
                else if (stage == "ConsultationAppended")
                {
                    var decision = payload.GetProperty("decision");
                    if (decision.GetProperty("phase").GetString() != "Atlas" ||
                        decision.GetProperty("outcome").GetString() != "Completed" ||
                        decision.GetProperty("tool").GetString() is not ("atlas.find_symbols" or "atlas.get_relationships" or "atlas.source_excerpt") ||
                        !Sha256Hex.IsValid(decision.GetProperty("sourceRevision").GetString()))
                    {
                        return null;
                    }

                    if (expectedInspection is not null && (decision.GetProperty("tool").GetString() != expectedInspection.Name ||
                        decision.GetProperty("sourceRevision").GetString() != expectedInspection.SourceRevision ||
                        decision.GetProperty("resultCount").GetInt32() != expectedInspection.ResultCount))
                    {
                        return null;
                    }

                    ordinal = decision.GetProperty("consultationOrdinal").GetInt32();
                }

                stages.Add((row, stage, attempt, lease, outcome, status, ordinal));
            }

            var starts = stages.Where(s => s.Stage == "RoundStarted").ToArray();
            var leases = stages.Where(s => s.Stage == "LeaseLinked").ToArray();
            var providers = stages.Where(s => s.Stage == "ProviderObserved").ToArray();
            if (starts.Length != 1 || leases.Length != 1 || providers.Length != 1 ||
                (requireQualified && qualifiedRound != true))
            {
                return null;
            }

            var start = starts[0];
            var admitted = leases[0];
            var providerStage = providers[0];
            if (start.Row.Sequence >= admitted.Row.Sequence || admitted.Row.Sequence >= providerStage.Row.Sequence ||
                admitted.Lease != leaseId || providerStage.Lease != leaseId ||
                stages.Any(s => s.Attempt != start.Attempt || s.Row.Model != start.Row.Model ||
                    s.Row.SourceSha256 != start.Row.SourceSha256) ||
                providerStage.Status is not (>= 200 and <= 299) ||
                (expectedProviderOutcome is not null && providerStage.Outcome != expectedProviderOutcome) ||
                (providerStage.Outcome is not ("AnswerReturned" or "AnswerRejected") &&
                    !(qualifiedRound == true && providerStage.Outcome == "NativeToolReturned")))
            {
                return null;
            }

            long? consultationSequence = null;
            if (identity.ConsultationOrdinal is { } requested)
            {
                var consultations = stages.Where(s => s.Stage == "ConsultationAppended").ToArray();
                if (consultations.Length != 1 || consultations[0].Ordinal != requested ||
                    consultations[0].Row.Sequence <= providerStage.Row.Sequence ||
                    (providerStage.Outcome != "AnswerReturned" && !(qualifiedRound == true && providerStage.Outcome == "NativeToolReturned")))
                {
                    return null;
                }

                consultationSequence = consultations[0].Row.Sequence;
            }

            return new CaptureRoundEvidence(leaseId, start.Row.Sequence, admitted.Row.Sequence,
                providerStage.Row.Sequence, consultationSequence);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }
}
