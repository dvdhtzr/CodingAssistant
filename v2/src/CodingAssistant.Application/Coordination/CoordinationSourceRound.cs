using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Application.Coordination;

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
