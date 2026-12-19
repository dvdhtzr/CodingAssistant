using System.Text.Json;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Discovery;

public enum InterviewSpeaker
{
    Owner,
    Assistant,
}

public enum ChoiceKind
{
    Single,
    Multiple,
}

/// <summary>
/// Optional answer options the Product Owner proposes for a question. A suggestion only: free-text
/// answers always remain valid and nothing is selected on the owner's behalf.
/// </summary>
public sealed record InterviewChoice(ChoiceKind Kind, IReadOnlyList<string> Options);

/// <summary>A Product Owner reply as returned by the agent, before it is saved.</summary>
public sealed record InterviewReply(string Message, bool ReadyForSpecification, InterviewChoice? Choice = null);

/// <summary>The project's interview session: the model pinned on the first turn, and readiness.</summary>
public sealed class InterviewSession
{
    // For EF Core materialization only.
    private InterviewSession()
    {
        Model = "";
    }

    public ProjectId ProjectId { get; private set; }

    /// <summary>Pinned on the first turn; every later turn uses the same model.</summary>
    public string Model { get; private set; }

    public bool ReadyForSpecification { get; internal set; }

    internal static InterviewSession Start(ProjectId projectId, string model) =>
        new() { ProjectId = projectId, Model = ModelName.Require(model) };
}

/// <summary>One saved interview message. Sequences start at 1 and alternate speakers.</summary>
public sealed class InterviewMessage
{
    // For EF Core materialization only.
    private InterviewMessage()
    {
        Content = "";
    }

    public ProjectId ProjectId { get; private set; }

    public int Sequence { get; private set; }

    public InterviewSpeaker Speaker { get; private set; }

    public string Content { get; private set; }

    public ChoiceKind? ChoiceKind { get; private set; }

    public string? ChoiceOptionsJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public InterviewChoice? Choice =>
        ChoiceKind is { } kind && ChoiceOptionsJson is not null
            ? InterviewText.ValidChoice(new InterviewChoice(kind,
                JsonSerializer.Deserialize<string[]>(ChoiceOptionsJson) ?? []))
            : null;

    internal static InterviewMessage Create(ProjectId projectId, int sequence, InterviewSpeaker speaker, string content,
        InterviewChoice? choice, DateTimeOffset now) =>
        new()
        {
            ProjectId = projectId,
            Sequence = sequence,
            Speaker = speaker,
            Content = content,
            ChoiceKind = choice?.Kind,
            ChoiceOptionsJson = choice is null ? null : JsonSerializer.Serialize(choice.Options),
            CreatedUtc = now,
        };
}

public enum SpecificationStatus
{
    Draft,
    Approved,
    Superseded,
}

/// <summary>
/// A drafted product specification version. Approval binds the exact version and hash; any later
/// interview answer or new draft supersedes it. Approval is never permission to execute.
/// </summary>
public sealed class Specification
{
    public static readonly StateMachine<SpecificationStatus> Transitions = new([
        (SpecificationStatus.Draft, SpecificationStatus.Approved),
        (SpecificationStatus.Draft, SpecificationStatus.Superseded),
        (SpecificationStatus.Approved, SpecificationStatus.Superseded),
    ]);

    // For EF Core materialization only.
    private Specification()
    {
        Model = "";
        Content = "";
        Sha256 = "";
    }

    public ProjectId ProjectId { get; private set; }

    public int Version { get; private set; }

    public string Model { get; private set; }

    public string Content { get; private set; }

    /// <summary>Binding hash of (project, version, content); see <see cref="ComputeHash"/>.</summary>
    public string Sha256 { get; private set; }

    public SpecificationStatus Status { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset? ApprovedUtc { get; private set; }

    public bool IsActive => Status is SpecificationStatus.Draft or SpecificationStatus.Approved;

    public static Sha256Hex ComputeHash(ProjectId projectId, int version, string content) =>
        CanonicalJson.Hash(new { schema = "codingassistant-spec-v2", projectId = projectId.Value, version, content });

    internal static Specification Draft(ProjectId projectId, int version, string model, string content, DateTimeOffset now) =>
        new()
        {
            ProjectId = projectId,
            Version = version,
            Model = ModelName.Require(model),
            Content = content,
            Sha256 = ComputeHash(projectId, version, content).Value,
            Status = SpecificationStatus.Draft,
            CreatedUtc = now,
        };

    internal void Approve(DateTimeOffset now)
    {
        Status = Transitions.Move(Status, SpecificationStatus.Approved);
        ApprovedUtc = now;
    }

    internal void Supersede()
    {
        Status = Transitions.Move(Status, SpecificationStatus.Superseded);
        ApprovedUtc = null;
    }
}
