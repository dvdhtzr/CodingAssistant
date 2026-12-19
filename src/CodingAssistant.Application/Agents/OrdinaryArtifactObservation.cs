using System.Text.Json;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Agents;

/// <summary>One request-local optional accepted-candidate sink. No response text, inference
/// authority or retrospective matching. The caller consumes it only inside the successful save.</summary>
public sealed class OrdinaryArtifactObservation
{
    private Candidate? _candidate;

    private sealed record Candidate(ProjectId Project, AgentRole Role, string Model, string? SourceSha256,
        string ReferenceSha256, string InvocationId, int Round, int Attempt, AgentObservationOperation Operation,
        ObservedOrdinaryLease Lease);

    public void Reset() => _candidate = null;

    public void Accept(AgentCall call, AgentTraceContext trace, ObservedOrdinaryLease lease)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("artifact.candidate.accept");
        try
        {
            _candidate = trace.Operation is { } operation && trace.Path == AgentObservationPath.Pipeline &&
                HexId.IsValid(lease.LeaseId) && HexId.IsValid(trace.InvocationId) && trace.Round > 0 && trace.Attempt > 0
                ? new(call.ProjectId, call.Role, call.Model, call.SourceSha256, Sha256Hex.Of(call.ReferenceId).Value,
                    trace.InvocationId, trace.Round, trace.Attempt, operation, lease) : null;
        }
        catch (Exception)
        {
            _candidate = null;
        }
    }

    public ActivityEvent? Receipt(string artifactType, string artifactId, long? artifactSequence,
        Func<string> artifactHash, DateTimeOffset now)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("artifact.receipt.construct");
        var candidate = _candidate;
        _candidate = null; // Never reuse a candidate after a save or a rejected save.
        if (candidate is null)
        {
            return null;
        }

        try
        {
            using var hashTiming = Ao4PerformanceDiagnostics.Start("artifact.receipt.hash");
            var hash = artifactHash();
            hashTiming?.Stop();
            if (!Sha256Hex.IsValid(hash))
            {
                return null;
            }

            using var serializeTiming = Ao4PerformanceDiagnostics.Start("artifact.receipt.serialize");
            return ActivityEvent.Create(candidate.Project, "ObservatoryArtifactSaved", now, new ActivityDetails(
                ActivityActors.From(candidate.Role), ReferenceType: "ObservatoryArtifact", ReferenceId: candidate.Lease.LeaseId,
                ReferenceSequence: artifactSequence, SourceSha256: candidate.SourceSha256, Model: candidate.Model,
                PayloadJson: JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    operation = candidate.Operation.ToString(),
                    invocationId = candidate.InvocationId,
                    round = candidate.Round,
                    attempt = candidate.Attempt,
                    referenceSha256 = candidate.ReferenceSha256,
                    artifactType,
                    artifactId,
                    artifactSha256 = hash,
                    modelDigest = candidate.Lease.ModelDigest,
                    responseSha256 = candidate.Lease.ResponseSha256,
                })));
        }
        catch (Exception)
        {
            return null;
        }
    }

    public IReadOnlyList<ActivityEvent> Receipts(string artifactType, string artifactId, long? artifactSequence,
        Func<string> artifactHash, DateTimeOffset now) =>
        Receipt(artifactType, artifactId, artifactSequence, artifactHash, now) is { } receipt ? [receipt] : [];

    public IReadOnlyList<ActivityEvent> With(ActivityEvent existing, string artifactType, string artifactId,
        long? artifactSequence, Func<string> artifactHash, DateTimeOffset now) =>
        Receipt(artifactType, artifactId, artifactSequence, artifactHash, now) is { } receipt ? [existing, receipt] : [existing];
}
