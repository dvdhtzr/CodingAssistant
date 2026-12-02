using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Skills;

public enum SkillReviewDecision
{
    ApproveLocalUse,
    Revoke,
}

/// <summary>
/// One owner decision about a catalog skill in one project (v1 <c>skill_review_events</c>). The
/// history is append-only. An approval allows the skill's fixed instructions to be offered to one
/// role as advisory context; it never grants tools, execution, network or file access.
/// </summary>
public sealed class SkillReviewEvent
{
    public const int MaxRevisions = 100;

    // For EF Core materialization only.
    private SkillReviewEvent()
    {
        SkillName = Version = ContentSha256 = License = ReviewSha256 = "";
    }

    public ProjectId ProjectId { get; private set; }

    public string SkillName { get; private set; }

    public int Revision { get; private set; }

    public AgentRole Role { get; private set; }

    public string Version { get; private set; }

    public string ContentSha256 { get; private set; }

    public string License { get; private set; }

    /// <summary>Hash of exactly what the owner reviewed; a changed skill makes the review stale.</summary>
    public string ReviewSha256 { get; private set; }

    public SkillReviewDecision Decision { get; private set; }

    public bool LocalUseConfirmed { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public static SkillReviewEvent Record(ProjectId projectId, string skillName, int revision, AgentRole role,
        string version, string contentSha256, string license, string reviewSha256, SkillReviewDecision decision,
        DateTimeOffset now) =>
        revision is < 1 or > MaxRevisions
            ? throw new DomainException(ErrorCode.SkillReviewLimit)
            : new SkillReviewEvent
            {
                ProjectId = projectId,
                SkillName = skillName,
                Revision = revision,
                Role = role,
                Version = version,
                ContentSha256 = contentSha256,
                License = license,
                ReviewSha256 = Sha256Hex.Parse(reviewSha256).Value,
                Decision = decision,
                LocalUseConfirmed = decision == SkillReviewDecision.ApproveLocalUse,
                CreatedUtc = now,
            };
}

public enum SkillUseStatus
{
    Admitted,
    ResponseReturned,
    CallFailed,
}

/// <summary>
/// Durable receipt that an approved skill's instructions were given to one model call (v1 had a
/// separate table per role; v2 uses one). It binds the exact review, content, operation, context
/// hash and model. The request ID is an idempotency key: one request, one use.
/// </summary>
public sealed class SkillUse
{
    public const int MaxUsesPerProject = 200;

    public static readonly StateMachine<SkillUseStatus> Transitions = new([
        (SkillUseStatus.Admitted, SkillUseStatus.ResponseReturned),
        (SkillUseStatus.Admitted, SkillUseStatus.CallFailed),
    ]);

    // For EF Core materialization only.
    private SkillUse()
    {
        RequestId = SkillName = ReviewSha256 = ContentSha256 = Operation = ContextSha256 = Model = "";
    }

    public ProjectId ProjectId { get; private set; }

    public string RequestId { get; private set; }

    public string SkillName { get; private set; }

    public AgentRole Role { get; private set; }

    public int ReviewRevision { get; private set; }

    public string ReviewSha256 { get; private set; }

    public string ContentSha256 { get; private set; }

    /// <summary>What the skill was used for, for example <c>interview-turn</c>.</summary>
    public string Operation { get; private set; }

    /// <summary>Hash of the exact context the model received.</summary>
    public string ContextSha256 { get; private set; }

    public string Model { get; private set; }

    public SkillUseStatus Status { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset? FinishedUtc { get; private set; }

    public static SkillUse Admit(ProjectId projectId, string requestId, string skillName, AgentRole role,
        int reviewRevision, string reviewSha256, string contentSha256, string operation, Sha256Hex context, string model,
        DateTimeOffset now) =>
        new()
        {
            ProjectId = projectId,
            RequestId = HexId.Require(requestId),
            SkillName = skillName,
            Role = role,
            ReviewRevision = reviewRevision,
            ReviewSha256 = reviewSha256,
            ContentSha256 = contentSha256,
            Operation = operation,
            ContextSha256 = context.Value,
            Model = ModelName.Require(model),
            Status = SkillUseStatus.Admitted,
            CreatedUtc = now,
        };

    public void Finish(bool returned, DateTimeOffset now)
    {
        Status = Transitions.Move(Status, returned ? SkillUseStatus.ResponseReturned : SkillUseStatus.CallFailed);
        FinishedUtc = now;
    }
}
