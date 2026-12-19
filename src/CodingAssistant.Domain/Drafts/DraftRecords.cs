using System.Text.RegularExpressions;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Drafts;

/// <summary>One file the draft model chose to write, with its purpose.</summary>
public sealed record PlannedProjectFile(string Path, string Purpose);

/// <summary>v1's draft bounds (<c>ProjectDraftStore</c>): 1-5 files, 16,000 characters each, 60,000 in all.</summary>
public static class DraftRules
{
    public const int MaxFiles = 5;

    public const int MaxTotalCharacters = 60000;

    /// <summary>The kinds of receipt a draft may record (v1 allowlist).</summary>
    public static readonly IReadOnlySet<string> EventKinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "BuildAccepted", "ModelPlanning", "PlanCorrectionRequested", "PlanAccepted", "FileStarted", "FileSaved",
        "StaticChecking", "ModelOutputReceived", "DraftGenerated", "DraftFailed", "DraftInterrupted", "ArchitectureBound",
    };

    /// <summary>
    /// A file manifest: 1-5 safe paths (INVALID_PROJECT_PATH otherwise), distinct ignoring case, each with a
    /// 5-240 character single-purpose description (v1 <c>ValidatePlan</c>).
    /// </summary>
    public static IReadOnlyList<PlannedProjectFile> ValidatePlan(IReadOnlyList<PlannedProjectFile>? plan)
    {
        if (plan is null || plan.Count is < 1 or > MaxFiles)
        {
            throw new DomainException(ErrorCode.InvalidProjectPlan);
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var accepted = new List<PlannedProjectFile>();
        foreach (var file in plan)
        {
            var path = SourceRules.SafePath(file.Path);
            var purpose = file.Purpose?.Trim();
            if (purpose is null || purpose.Length is < 5 or > 240 || !paths.Add(path) ||
                purpose.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            {
                throw new DomainException(ErrorCode.InvalidProjectPlan);
            }

            accepted.Add(new PlannedProjectFile(path, purpose));
        }

        return accepted;
    }
}

public enum ProjectDraftStatus
{
    Running,
    Generated,
    Failed,
    Interrupted,
}

/// <summary>
/// One owner-started, source-only project draft (v1 <c>project_drafts</c>), bound to the exact approved
/// specification and, when decisions exist, the exact approved architecture. Its output is never run or compiled.
/// </summary>
public sealed class ProjectDraft
{
    // For EF Core materialization only.
    private ProjectDraft()
    {
        Id = SpecificationSha256 = Model = Phase = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public int SpecificationVersion { get; private set; }

    public string SpecificationSha256 { get; private set; }

    public string Model { get; private set; }

    public ProjectDraftStatus Status { get; private set; }

    public string Phase { get; private set; }

    public string? ErrorCode { get; private set; }

    /// <summary>The bound architecture hash, or null for a spec-only draft made before any decision existed.</summary>
    public string? ArchitectureSha256 { get; private set; }

    public JobId? JobId { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    internal static ProjectDraft Create(ProjectId projectId, int specificationVersion, string specificationSha256, string model,
        string? architectureSha256, DateTimeOffset now) => new()
        {
            Id = HexId.New(),
            ProjectId = projectId,
            SpecificationVersion = specificationVersion,
            SpecificationSha256 = specificationSha256,
            Model = Inference.ModelName.Require(model),
            Status = ProjectDraftStatus.Running,
            Phase = "Queued",
            ArchitectureSha256 = architectureSha256,
            CreatedUtc = now,
            UpdatedUtc = now,
        };

    internal void AttachJob(JobId jobId) => JobId = jobId;

    internal void Move(ProjectDraftStatus status, string phase, string? error, DateTimeOffset now)
    {
        Status = status;
        Phase = phase;
        ErrorCode = error;
        UpdatedUtc = now;
    }
}

/// <summary>One host-written draft receipt: an allowlisted kind and a bounded single-line detail.</summary>
public sealed class ProjectDraftEvent
{
    // For EF Core materialization only.
    private ProjectDraftEvent()
    {
        DraftId = Kind = Detail = "";
    }

    public string DraftId { get; private set; }

    public int Sequence { get; private set; }

    public string Kind { get; private set; }

    public string Detail { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    internal static ProjectDraftEvent Create(string draftId, int sequence, string kind, string detail, DateTimeOffset now) =>
        DraftRules.EventKinds.Contains(kind) && !string.IsNullOrWhiteSpace(detail) && detail.Length <= 160 &&
        !detail.Any(char.IsControl)
            ? new() { DraftId = draftId, Sequence = sequence, Kind = kind, Detail = detail, CreatedUtc = now }
            : throw new DomainException(Domain.ErrorCode.InvalidState);
}

/// <summary>One generated draft file.</summary>
public sealed class ProjectDraftFile
{
    // For EF Core materialization only.
    private ProjectDraftFile()
    {
        DraftId = Path = Purpose = Content = Sha256 = "";
    }

    public string DraftId { get; private set; }

    public string Path { get; private set; }

    public string Purpose { get; private set; }

    public string Content { get; private set; }

    public string Sha256 { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    internal static ProjectDraftFile Create(string draftId, PlannedProjectFile file, string content, DateTimeOffset now) => new()
    {
        DraftId = draftId,
        Path = file.Path,
        Purpose = file.Purpose,
        Content = content,
        Sha256 = Sha256Hex.Of(content).Value,
        CreatedUtc = now,
    };
}

/// <summary>
/// One generated static HTML preview (v1 <c>html_artifacts</c>): a single self-contained page, validated to have no
/// scripts, links, forms, media, event handlers or URLs. Text only; never served as an app.
/// </summary>
public sealed partial class HtmlArtifact
{
    /// <summary>The two small models v1 allows for previews.</summary>
    public static readonly IReadOnlyList<string> Models = ["qwen3.5:4b", "qwen2.5-coder:3b"];

    // For EF Core materialization only.
    private HtmlArtifact()
    {
        Id = Model = Html = Sha256 = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string Model { get; private set; }

    public string Html { get; private set; }

    public string Sha256 { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public static HtmlArtifact Create(ProjectId projectId, string model, string generated, DateTimeOffset now)
    {
        if (!Models.Contains(model))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var html = Validate(generated);
        return new() { Id = HexId.New(), ProjectId = projectId, Model = model, Html = html, Sha256 = Sha256Hex.Of(html).Value, CreatedUtc = now };
    }

    /// <summary>v1 <c>HtmlArtifactStore.Validate</c>: one complete static page, or MODEL_OUTPUT_REJECTED.</summary>
    public static string Validate(string? generated)
    {
        if (string.IsNullOrWhiteSpace(generated))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var text = generated.Trim();

        // Some local models include Markdown wrappers despite the system prompt.
        if (text.StartsWith("```html", StringComparison.OrdinalIgnoreCase) && text.EndsWith("```", StringComparison.Ordinal))
        {
            var line = text.IndexOf('\n');
            if (line > 0)
            {
                text = text[(line + 1)..^3].Trim();
            }
        }

        return text.Length is < 40 or > 8000 || !text.StartsWith("<!doctype html>", StringComparison.OrdinalIgnoreCase) ||
            !HtmlOpen().IsMatch(text) || !BodyOpen().IsMatch(text) ||
            !text.Contains("</body>", StringComparison.OrdinalIgnoreCase) ||
            !text.Contains("</html>", StringComparison.OrdinalIgnoreCase) || Forbidden().IsMatch(text) || text.Contains('\0')
            ? throw new DomainException(ErrorCode.ModelOutputRejected)
            : text + "\n";
    }

    [GeneratedRegex(@"<html(?:\s|>)", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlOpen();

    [GeneratedRegex(@"<body(?:\s|>)", RegexOptions.IgnoreCase)]
    private static partial Regex BodyOpen();

    [GeneratedRegex(@"<\s*(script|iframe|frame|object|embed|link|form|img|audio|video|svg|math|base)\b|<meta\s+http-equiv\b|\bon[a-z]+\s*=|\b(href|src|srcset|action|formaction)\s*=|@import\b|url\s*\(|javascript\s*:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Forbidden();
}
