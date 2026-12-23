using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Atlas;

public enum ProjectGuideStatus
{
    Running,
    Completed,
    Failed,
    Interrupted,
}

/// <summary>
/// One owner-started guide to one imported commit, bound to the exact source revision and local model. It describes
/// saved text: nothing was built or run, and it is not a review or an approval.
/// </summary>
public sealed class ProjectGuide
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // For EF Core materialization only.
    private ProjectGuide()
    {
        Id = ImportId = SourceRevision = Model = SectionsJson = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string ImportId { get; private set; }

    public string SourceRevision { get; private set; }

    public string Model { get; private set; }

    /// <summary>The exact model file, when the local server could name it.</summary>
    public string? ModelDigest { get; private set; }

    public ProjectGuideStatus Status { get; private set; }

    public string? ErrorCode { get; private set; }

    public JobId? JobId { get; private set; }

    public string SectionsJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    /// <summary>The parts saved so far, in reading order. A part that guides no longer have is not shown.</summary>
    public IReadOnlyList<GuideSection> Sections =>
        [.. (JsonSerializer.Deserialize<GuideSection[]>(SectionsJson, Json) ?? []).Where(s => Enum.IsDefined(s.Kind))];

    public static ProjectGuide Start(AtlasImport import, string model, string? modelDigest, DateTimeOffset now) => new()
    {
        Id = HexId.New(),
        ProjectId = import.ProjectId,
        ImportId = import.Id,
        SourceRevision = import.SourceRevision,
        Model = model,
        ModelDigest = modelDigest,
        Status = ProjectGuideStatus.Running,
        SectionsJson = "[]",
        CreatedUtc = now,
        UpdatedUtc = now,
    };

    public void AttachJob(JobId job) => JobId ??= job;

    /// <summary>Saves the next part. Parts are written once, in order, and only while the guide is running.</summary>
    public void Save(GuideSection section, DateTimeOffset now)
    {
        var sections = Sections;
        if (Status != ProjectGuideStatus.Running || Array.IndexOf(Enum.GetValues<GuideSectionKind>(), section.Kind) != sections.Count)
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }

        SectionsJson = JsonSerializer.Serialize<IEnumerable<GuideSection>>([.. sections, section], Json);
        UpdatedUtc = now;
    }

    /// <summary>Completes a guide that has all its parts and at least one checked statement; anything else is a failure.</summary>
    public void Finish(DateTimeOffset now)
    {
        var sections = Sections;
        if (sections.Count != Enum.GetValues<GuideSectionKind>().Length)
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }

        if (sections.Any(s => s.Statements.Count > 0))
        {
            End(ProjectGuideStatus.Completed, null, now);
        }
        else
        {
            End(ProjectGuideStatus.Failed, Domain.ErrorCode.ModelOutputRejected.Code, now);
        }
    }

    public void Fail(string code, DateTimeOffset now) => End(ProjectGuideStatus.Failed, code, now);

    public void Interrupt(DateTimeOffset now) => End(ProjectGuideStatus.Interrupted, null, now);

    /// <summary>A guide ends once. A late result never replaces an owner's stop.</summary>
    private void End(ProjectGuideStatus status, string? code, DateTimeOffset now)
    {
        if (Status == ProjectGuideStatus.Running)
        {
            (Status, ErrorCode, UpdatedUtc) = (status, code, now);
        }
    }
}
