using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Projects;

/// <summary>
/// A project the team works on (v1: "task"). Creation is idempotent per client request ID.
/// Every project-scoped row in the database is deleted with its project.
/// </summary>
public sealed class Project
{
    // Limits and text rules match v1 (TaskStore.CreateTask).
    public const int MaxTitleLength = 140;
    public const int MaxObjectiveLength = 4000;

    private Project(ProjectId id, string requestId, string title, string objective, DateTimeOffset createdUtc)
    {
        Id = id;
        RequestId = requestId;
        Title = title;
        Objective = objective;
        CreatedUtc = createdUtc;
    }

    public ProjectId Id { get; private set; }

    /// <summary>Client-chosen 32-hex idempotency key. A retried create returns the same project.</summary>
    public string RequestId { get; private set; }

    public string Title { get; private set; }

    public string Objective { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    /// <summary>Optimistic-concurrency revision; increases on every change.</summary>
    public int Revision { get; private set; } = 1;

    public ProjectLanguageTarget? LanguageTarget { get; private set; }
    public string? LanguageTargetDigest { get; private set; }
    public ProjectFrameworkTarget? FrameworkTarget { get; private set; }
    public string? FrameworkTargetDigest { get; private set; }

    public void SetLanguageTarget(ProjectLanguageTarget target, int expectedRevision)
    {
        if (expectedRevision != Revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
        LanguageTarget = target.Require();
        LanguageTargetDigest = LanguageTarget.Digest();
        Revision++;
    }

    public void SetFrameworkTarget(ProjectFrameworkTarget target, int expectedRevision)
    {
        if (expectedRevision != Revision)
            throw new DomainException(ErrorCode.StaleRevision);
        var required = target.Require();
        if (LanguageTarget?.Language != required.RequiredLanguage)
            throw new DomainException(ErrorCode.InvalidInput);
        FrameworkTarget = required;
        FrameworkTargetDigest = required.Digest();
        Revision++;
    }

    public static Project Create(string? requestId, string? title, string? objective, DateTimeOffset now) =>
        new(ProjectId.New(), HexId.Require(requestId), CleanText(title, MaxTitleLength),
            CleanText(objective, MaxObjectiveLength), now);

    /// <summary>True when a retried create carries the same content as this project.</summary>
    public bool Matches(string? title, string? objective) =>
        Title == CleanText(title, MaxTitleLength) && Objective == CleanText(objective, MaxObjectiveLength);

    private static string CleanText(string? text, int maxLength)
    {
        var clean = text?.Trim();
        if (string.IsNullOrEmpty(clean) || clean.Length > maxLength ||
            clean.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return clean;
    }
}
