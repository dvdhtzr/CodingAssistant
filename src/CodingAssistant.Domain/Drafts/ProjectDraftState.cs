using System.Text;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Drafts;

/// <summary>
/// One project draft with its receipts and files, checked against the planning state (v1 <c>ProjectDraftStore</c>).
/// Every save and the final completion re-check that the specification and architecture are still the bound ones;
/// stale output never becomes a completed draft.
/// </summary>
public sealed partial class ProjectDraftState
{
    private readonly List<ProjectDraftEvent> _events;
    private readonly List<ProjectDraftFile> _files;
    private readonly List<object> _added = [];

    public ProjectDraftState(PlanningState planning, ProjectDraft draft, IEnumerable<ProjectDraftEvent> events,
        IEnumerable<ProjectDraftFile> files)
    {
        Planning = planning;
        Draft = draft;
        _events = [.. events.OrderBy(e => e.Sequence)];
        _files = [.. files.OrderBy(f => f.CreatedUtc).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    public PlanningState Planning { get; }

    public ProjectDraft Draft { get; }

    public IReadOnlyList<ProjectDraftEvent> Events => _events;

    public IReadOnlyList<ProjectDraftFile> Files => _files;

    /// <summary>New entities created by the last change, for the store to insert.</summary>
    public IReadOnlyList<object> Added => _added;

    /// <summary>
    /// The architecture a new draft must bind (v1 <c>Capture</c>): the ready binding; null when no decision exists
    /// yet (a spec-only draft); otherwise ARCHITECTURE_NOT_READY. Partial or stale choices fail closed.
    /// </summary>
    public static ArchitectureBinding? Capture(PlanningState planning) => planning.Architecture switch
    {
        { Ready: true } ready => ready,
        { Status: ArchitectureReadinessStatus.NoDecisions } => null,
        _ => throw new DomainException(ErrorCode.ArchitectureNotReady),
    };

    /// <summary>Admits a draft for the exact approved specification and the architecture the caller saw.</summary>
    public static ProjectDraftState Admit(PlanningState planning, int specificationVersion, string? specificationSha256,
        string? architectureSha256, DateTimeOffset now)
    {
        var spec = planning.RequireApprovedSpecification(specificationVersion, specificationSha256);
        var architecture = Capture(planning);
        if (architecture?.Sha256 != architectureSha256)
        {
            throw new DomainException(ErrorCode.ArchitectureConflict);
        }

        var draft = ProjectDraft.Create(planning.ProjectId, spec.Version, spec.Sha256, spec.Model, architecture?.Sha256, now);
        var state = new ProjectDraftState(planning, draft, [], []);
        state._added.Add(draft);
        // Admission receipts leave the phase "Queued", as in v1.
        state.Record("BuildAccepted", architecture is null
            ? "Legacy spec-only draft; no architecture decisions approved"
            : "Approved spec and architecture bound; no code execution", now, setPhase: false);
        if (architecture is not null)
        {
            state.Record("ArchitectureBound", "Owner-approved architecture SHA-256 " + architecture.Sha256, now, setPhase: false);
        }

        return state;
    }

    /// <summary>The bound architecture, while it is still the one in force.</summary>
    public ArchitectureBinding? Architecture => Draft.ArchitectureSha256 is null ? null : Planning.Architecture;

    /// <summary>The approved specification text, with the architecture instructions when bound (v1 source specification).</summary>
    public string SourceSpecification => Planning.Specification!.Content +
        (Architecture is { } bound ? "\n\n" + bound.AsModelInstructions() : "");

    public void AttachJob(JobId jobId) => Draft.AttachJob(jobId);

    /// <summary>The specification and architecture are still the bound ones (v1 <c>RequireApprovedSpec</c>).</summary>
    public void RequireCurrent()
    {
        if (Planning.Specification is not { Status: SpecificationStatus.Approved } spec ||
            spec.Version != Draft.SpecificationVersion || spec.Sha256 != Draft.SpecificationSha256)
        {
            throw new DomainException(ErrorCode.SpecificationConflict);
        }

        ArchitectureBinding? current;
        try
        {
            current = Capture(Planning);
        }
        catch (DomainException)
        {
            throw new DomainException(ErrorCode.ArchitectureConflict);
        }

        if (current?.Sha256 != Draft.ArchitectureSha256)
        {
            throw new DomainException(ErrorCode.ArchitectureConflict);
        }
    }

    /// <summary>Records a progress receipt for a running draft; its kind becomes the draft's phase (v1 <c>Note</c>).</summary>
    public void Note(string kind, string detail, DateTimeOffset now) => Record(kind, detail, now, setPhase: true);

    private void Record(string kind, string detail, DateTimeOffset now, bool setPhase)
    {
        var entry = ProjectDraftEvent.Create(Draft.Id, (_events.Count == 0 ? 0 : _events[^1].Sequence) + 1, kind, detail, now);
        _events.Add(entry);
        _added.Add(entry);
        if (setPhase)
        {
            Draft.Move(Draft.Status, kind, Draft.ErrorCode, now);
        }
    }

    /// <summary>Saves one planned file, within the draft limits and the bound architecture.</summary>
    public void SaveFile(PlannedProjectFile file, string source, DateTimeOffset now)
    {
        var path = SourceRules.SafePath(file.Path);
        var content = SourceRules.ValidateSource(path, source);
        if (Draft.Status != ProjectDraftStatus.Running)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        RequireCurrent();
        Architecture?.ValidateSourcePath(path);
        if (_files.Count >= DraftRules.MaxFiles || _files.Sum(f => f.Content.Length) + content.Length > DraftRules.MaxTotalCharacters)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var saved = ProjectDraftFile.Create(Draft.Id, file with { Path = path }, content, now);
        _files.Add(saved);
        _added.Add(saved);
        Note("FileSaved", $"{path} saved ({Encoding.UTF8.GetByteCount(content)} bytes)", now);
    }

    /// <summary>
    /// Concludes a running draft. A success whose approvals changed meanwhile becomes a failure; a failure reason
    /// is kept only if it is an error-code-shaped word (v1).
    /// </summary>
    public void Finish(bool success, string? reason, DateTimeOffset now)
    {
        if (Draft.Status != ProjectDraftStatus.Running)
        {
            return;
        }

        var (kind, detail, status) = success
            ? ("DraftGenerated", "Source files generated; no tests executed", ProjectDraftStatus.Generated)
            : ("DraftFailed", "Draft generation stopped without execution", ProjectDraftStatus.Failed);
        if (!success && (reason is null || !ReasonPattern().IsMatch(reason)))
        {
            reason = "GENERATION_FAILED";
        }

        if (success)
        {
            try
            {
                RequireCurrent();
            }
            catch (DomainException error)
            {
                (kind, detail, status, reason) = ("DraftFailed",
                    "Approved inputs changed; stale output is not a completed build", ProjectDraftStatus.Failed, error.Error.Code);
            }
        }

        Note(kind, detail, now);
        Draft.Move(status, kind, reason, now);
    }

    /// <summary>Stops a running draft (owner cancel or restart). Nothing retries automatically.</summary>
    public void Interrupt(DateTimeOffset now)
    {
        if (Draft.Status != ProjectDraftStatus.Running)
        {
            return;
        }

        Note("DraftInterrupted", "The local job was interrupted; nothing will auto-retry", now);
        Draft.Move(ProjectDraftStatus.Interrupted, "DraftInterrupted", "PROCESS_INTERRUPTED", now);
    }

    /// <summary>The files for a ZIP download, only for a completed draft.</summary>
    public IReadOnlyList<(string Path, byte[] Content)> DownloadableFiles() =>
        Draft.Status == ProjectDraftStatus.Generated && _files.Count is >= 1 and <= DraftRules.MaxFiles
            ? [.. _files.Select(f => (SourceRules.SafePath(f.Path), Encoding.UTF8.GetBytes(f.Content)))]
            : throw new DomainException(ErrorCode.BuildNotComplete);

    [GeneratedRegex("^[A-Z_]{3,60}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReasonPattern();
}
