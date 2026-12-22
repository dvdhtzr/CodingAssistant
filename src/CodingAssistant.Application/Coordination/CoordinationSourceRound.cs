using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Coordination;

/// <summary>Read-only source authority derived from the exact persisted reservation.</summary>
public sealed record CoordinationSourceAuthority(
    string GrantId, string GrantSha256, string IntentId, string JobId, string RunId,
    string AdmissionSha256, string Model, string ModelDigest);

/// <summary>Checks one coordinated source task against the current durable grant and the installed models.</summary>
public interface ICoordinationSourceRounds
{
    Task<CoordinationModel[]> ResolvePinsAsync(ProjectId project, CancellationToken cancellation);

    Task RequireRoundAsync(CoordinationSourceRound round, CancellationToken cancellation);
}

/// <summary>Host-only request-local binding for one source task. A durable lease is
/// admitted only after the original reservation and current task are re-read.</summary>
public sealed record CoordinationSourceRound(JobContext Job, CoordinationSourceAuthority Authority,
    string WorkItemId, string SourceSha256)
{
    public string ReferenceId => EngineeringRunState.ReferenceFor(Authority.RunId, WorkItemId);

    public string NonCandidatePayload() => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        kind = "CoordinatedQualifiedNonCandidate",
        admission = AdmissionPayload(),
    });

    public string AdmissionPayload() => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        Authority.GrantId,
        Authority.GrantSha256,
        Authority.IntentId,
        Authority.JobId,
        Authority.RunId,
        Authority.AdmissionSha256,
        Authority.ModelDigest,
        WorkItemId,
        SourceSha256,
    });
}
