using System.Text.Json;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Reviews;

public enum ProjectReviewStatus
{
    Running,

    /// <summary>Every place it names is in the snapshot and it can be read. Nobody has said that it is right.</summary>
    Reported,
    Failed,
    Interrupted,
}

/// <summary>One claim the owner wants placed against the snapshot.</summary>
public sealed record ReviewClaim(string Id, string Text);

/// <summary>
/// One review of a saved snapshot: the owner asks what is wrong with it, or whether some claims about it
/// hold, and a local model answers in places rather than prose. The snapshot is never changed and nothing
/// here runs it. What is saved is where the review says things are, which is checkable against the files.
/// </summary>
public sealed class ProjectReview
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // For EF Core materialization only.
    private ProjectReview()
    {
        Id = ImportId = SourceRevision = Request = Model = ClaimsJson = FindingsJson = VerdictsJson = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string ImportId { get; private set; }

    public string SourceRevision { get; private set; }

    /// <summary>What the owner asked for, in their words.</summary>
    public string Request { get; private set; }

    public string Model { get; private set; }

    public string? ModelDigest { get; private set; }

    public ProjectReviewStatus Status { get; private set; }

    public string? ErrorCode { get; private set; }

    public JobId? JobId { get; private set; }

    public string? Summary { get; private set; }

    public string ClaimsJson { get; private set; }

    public string FindingsJson { get; private set; }

    public string VerdictsJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public IReadOnlyList<ReviewClaim> Claims => JsonSerializer.Deserialize<ReviewClaim[]>(ClaimsJson, Json) ?? [];

    public IReadOnlyList<ReviewFinding> Findings => JsonSerializer.Deserialize<ReviewFinding[]>(FindingsJson, Json) ?? [];

    public IReadOnlyList<ReviewClaimVerdict> Verdicts =>
        JsonSerializer.Deserialize<ReviewClaimVerdict[]>(VerdictsJson, Json) ?? [];

    public static ProjectReview Start(AtlasImport import, string request, IReadOnlyList<ReviewClaim> claims, string model,
        string? modelDigest, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(import);
        ArgumentNullException.ThrowIfNull(claims);
        request = (request ?? "").Trim();
        if (request.Length is < ReviewRules.MinRequest or > ReviewRules.MaxRequest ||
            claims.Count > ReviewRules.MaxClaims ||
            claims.Any(claim => claim.Id.Trim() != claim.Id || claim.Id.Length is 0 or > ReviewRules.MaxName
                || claim.Text.Trim().Length is 0 or > ReviewRules.MaxRequest) ||
            claims.Select(claim => claim.Id).Distinct(StringComparer.Ordinal).Count() != claims.Count)
        {
            throw new DomainException(Domain.ErrorCode.InvalidInput);
        }

        return new ProjectReview
        {
            Id = HexId.New(),
            ProjectId = import.ProjectId,
            ImportId = import.Id,
            SourceRevision = import.SourceRevision,
            Request = request,
            Model = model,
            ModelDigest = modelDigest,
            Status = ProjectReviewStatus.Running,
            ClaimsJson = JsonSerializer.Serialize(claims, Json),
            FindingsJson = "[]",
            VerdictsJson = "[]",
            CreatedUtc = now,
            UpdatedUtc = now,
        };
    }

    public void AttachJob(JobId job) => JobId ??= job;

    /// <summary>
    /// Saves a review whose places are all in the snapshot. They are checked again here, against the
    /// snapshot's own files, so a review that was never checked cannot be saved by another path.
    /// </summary>
    public void Report(string summary, IReadOnlyList<ReviewFinding> findings, IReadOnlyList<ReviewClaimVerdict> verdicts,
        IReadOnlyDictionary<string, GuideFile> files, DateTimeOffset now)
    {
        var check = ReviewRules.Check(findings, verdicts, files, [.. Claims.Select(claim => claim.Id)]);
        if (Status != ProjectReviewStatus.Running || check.Problem is not null ||
            (summary ?? "").Length is < ReviewRules.MinSummary or > ReviewRules.MaxSummary)
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }

        Summary = summary;
        FindingsJson = JsonSerializer.Serialize(check.Findings, Json);
        VerdictsJson = JsonSerializer.Serialize(check.Verdicts, Json);
        End(ProjectReviewStatus.Reported, null, now);
    }

    public void Fail(string code, DateTimeOffset now) => End(ProjectReviewStatus.Failed, code, now);

    public void Interrupt(DateTimeOffset now) => End(ProjectReviewStatus.Interrupted, null, now);

    private void End(ProjectReviewStatus status, string? code, DateTimeOffset now)
    {
        if (Status == ProjectReviewStatus.Running)
        {
            (Status, ErrorCode, UpdatedUtc) = (status, code, now);
        }
    }
}
