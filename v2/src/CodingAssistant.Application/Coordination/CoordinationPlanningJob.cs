using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Coordination;

/// <summary>Durable job input containing no prompts, credentials or source content.
/// This digest is additional to the job ID and the intent's complete binding.</summary>
public sealed record CoordinationPlanningJob(string GrantId, int GrantRevision, string GrantSha256,
    CoordinationPlanningInput Input)
{
    public const string JobKind = "coordination.planning";

    public string Digest() => CanonicalJson.Hash(this).Value;
}
