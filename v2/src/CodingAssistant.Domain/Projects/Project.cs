using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Projects;

/// <summary>
/// A project the team works on (v1: "task"). V0 holds only identity and the owner's
/// objective; slice V1 adds the project workflow. Every project-scoped row in the
/// database is deleted with its project.
/// </summary>
public sealed class Project
{
    public const int MaxTitleLength = 200;
    public const int MaxObjectiveLength = 8000;

    private Project(ProjectId id, string title, string objective, DateTimeOffset createdUtc)
    {
        Id = id;
        Title = title;
        Objective = objective;
        CreatedUtc = createdUtc;
    }

    public ProjectId Id { get; private set; }

    public string Title { get; private set; }

    public string Objective { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    /// <summary>Optimistic-concurrency revision; increases on every change.</summary>
    public int Revision { get; private set; } = 1;

    public static Project Create(string? title, string? objective, DateTimeOffset now)
    {
        var cleanTitle = title?.Trim();
        var cleanObjective = objective?.Trim();
        if (string.IsNullOrEmpty(cleanTitle) || cleanTitle.Length > MaxTitleLength ||
            string.IsNullOrEmpty(cleanObjective) || cleanObjective.Length > MaxObjectiveLength ||
            cleanTitle.Any(char.IsControl))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new Project(ProjectId.New(), cleanTitle, cleanObjective, now);
    }
}
