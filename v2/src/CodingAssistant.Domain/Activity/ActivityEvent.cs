using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Activity;

/// <summary>
/// One append-only fact about a project, written in the same transaction as the state
/// change it describes (ADR V2-001 §6.7). <see cref="Sequence"/> is global and strictly
/// increasing, so a client resumes with "events after N" for its project.
/// Payloads hold identifiers, states and codes only: never prompts, model output,
/// source content or credentials.
/// </summary>
public sealed class ActivityEvent
{
    public const int MaxPayloadLength = 4000;

    private ActivityEvent(ProjectId projectId, string kind, string payloadJson, DateTimeOffset createdUtc)
    {
        ProjectId = projectId;
        Kind = kind;
        PayloadJson = payloadJson;
        CreatedUtc = createdUtc;
    }

    /// <summary>Assigned by the database on insert.</summary>
    public long Sequence { get; private set; }

    public ProjectId ProjectId { get; private set; }

    /// <summary>A stable dotted name such as <c>job.started</c>.</summary>
    public string Kind { get; private set; }

    public string PayloadJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public static ActivityEvent Create(ProjectId projectId, string kind, string payloadJson, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 100 || payloadJson.Length > MaxPayloadLength)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new ActivityEvent(projectId, kind, payloadJson, now);
    }
}
