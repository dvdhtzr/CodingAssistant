using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Activity;

/// <summary>Who an activity is attributed to: the host, the human owner, or one of the six roles.</summary>
public enum ActivityActor
{
    Host,
    HumanOwner,
    ProductOwner,
    SolutionArchitect,
    TechnicalLead,
    SoftwareEngineer,
    LeadSoftwareEngineer,
    QaEngineer,
}

/// <summary>Whether the host observed the fact itself or an agent proposed it.</summary>
public enum ActivityOrigin
{
    HostObservation,
    AgentProposal,
}

/// <summary>Optional structured details of an activity event; all identifiers, never content.</summary>
public sealed record ActivityDetails(
    ActivityActor Actor = ActivityActor.Host,
    ActivityActor? ToActor = null,
    string? ReferenceType = null,
    string? ReferenceId = null,
    long? ReferenceSequence = null,
    string? SourceSha256 = null,
    string? Model = null,
    ActivityOrigin Origin = ActivityOrigin.HostObservation,
    string PayloadJson = "{}");

/// <summary>
/// One append-only fact about a project, written in the same transaction as the state
/// change it describes (ADR V2-001 §6.7). <see cref="Sequence"/> is global and strictly
/// increasing, so a client resumes with "events after N" for its project. Category and
/// label come from <see cref="ActivityCatalog"/>. Nothing here holds prompts, model output,
/// source content or credentials.
/// </summary>
public sealed class ActivityEvent
{
    public const int MaxPayloadLength = 4000;
    public const int MaxReferenceLength = 200;

    // For EF Core materialization only.
    private ActivityEvent()
    {
        Kind = "";
        PayloadJson = "{}";
    }

    /// <summary>Assigned by the database on insert.</summary>
    public long Sequence { get; private set; }

    public ProjectId ProjectId { get; private set; }

    /// <summary>A kind from <see cref="ActivityCatalog"/>, such as <c>OllamaRequestStarted</c>.</summary>
    public string Kind { get; private set; }

    public ActivityCategory Category { get; private set; }

    public ActivityOrigin Origin { get; private set; }

    public ActivityActor Actor { get; private set; }

    public ActivityActor? ToActor { get; private set; }

    public string? ReferenceType { get; private set; }

    public string? ReferenceId { get; private set; }

    public long? ReferenceSequence { get; private set; }

    public string? SourceSha256 { get; private set; }

    public string? Model { get; private set; }

    public string PayloadJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public string Label => ActivityCatalog.LabelOf(Kind);

    public static ActivityEvent Create(ProjectId projectId, string kind, DateTimeOffset now, ActivityDetails? details = null)
    {
        details ??= new ActivityDetails();
        var category = ActivityCatalog.CategoryOf(kind);
        if (details.PayloadJson.Length > MaxPayloadLength ||
            details.ReferenceType?.Length > 60 || details.ReferenceId?.Length > MaxReferenceLength ||
            (details.SourceSha256 is not null && !Sha256Hex.IsValid(details.SourceSha256)) ||
            (details.Model is not null && !Inference.ModelName.IsValidLocal(details.Model)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new ActivityEvent
        {
            ProjectId = projectId,
            Kind = kind,
            Category = category,
            Origin = details.Origin,
            Actor = details.Actor,
            ToActor = details.ToActor,
            ReferenceType = details.ReferenceType,
            ReferenceId = details.ReferenceId,
            ReferenceSequence = details.ReferenceSequence,
            SourceSha256 = details.SourceSha256,
            Model = details.Model,
            PayloadJson = details.PayloadJson,
            CreatedUtc = now,
        };
    }
}

public static class ActivityActors
{
    public static ActivityActor From(AgentRole role) => Enum.Parse<ActivityActor>(role.ToString());
}
