using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

/// <summary>
/// Durable, append-only row for one owner disposition revision of a shared issue. Rows are never updated. The
/// key is (project, issue, revision), so a second write at the same revision is rejected by the database.
/// </summary>
public sealed class IssueDisposition
{
    private IssueDisposition()
    {
        IssueId = "";
        Decision = "";
        Rationale = "";
        OwnerId = "";
        ReferencesSha256 = "";
        CreatedUtc = DateTimeOffset.UnixEpoch;
    }

    private IssueDisposition(ProjectId projectId, IssueDispositionRecord record, DateTimeOffset now)
    {
        ProjectId = projectId;
        IssueId = record.IssueId;
        Revision = record.Revision;
        Decision = record.Decision;
        Rationale = record.Rationale;
        OwnerId = record.OwnerId;
        ReferencesSha256 = record.ReferencesSha256;
        CreatedUtc = now;
    }

    public ProjectId ProjectId { get; private set; }

    public string IssueId { get; private set; }

    public int Revision { get; private set; }

    public string Decision { get; private set; }

    public string Rationale { get; private set; }

    public string OwnerId { get; private set; }

    public string ReferencesSha256 { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public static IssueDisposition Create(ProjectId projectId, IssueDispositionRecord record, DateTimeOffset now) =>
        new(projectId, record, now);

    public IssueDispositionRecord ToRecord() => new(IssueId, Revision, Decision, Rationale, OwnerId, ReferencesSha256);
}
