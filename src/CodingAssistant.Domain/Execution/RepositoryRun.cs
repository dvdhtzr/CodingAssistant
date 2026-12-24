using System.Text.Json;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum RepositoryRunState
{
    Running,

    /// <summary>The run ended and its result is saved. The result may still be a failure.</summary>
    Recorded,

    /// <summary>Stopped by the owner or by a restart. Nothing is known about the project.</summary>
    Interrupted,
}

public enum RepositoryRunOutcome
{
    /// <summary>Every step passed. That is what the project's own programs say; it does not verify the project.</summary>
    Passed,

    /// <summary>A step of the project failed.</summary>
    Failed,

    /// <summary>The app could not carry out the run, so it says nothing about the project.</summary>
    Blocked,
}

/// <summary>
/// One owner-approved build and test of one exact version of a project from GitHub, in new containers. It keeps what was
/// approved: the version by its fingerprint, and the parts.
/// </summary>
public sealed class RepositoryRun
{
    public const int MaxReport = 1_000_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // For EF Core materialization only.
    private RepositoryRun()
    {
        Id = ImportId = SourceSha256 = Permission = TargetsJson = "";
    }

    /// <summary>Also the label of everything the run creates in Docker.</summary>
    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string ImportId { get; private set; }

    /// <summary>The fingerprint of every file of the commit, not only of those that were saved for reading.</summary>
    public string SourceSha256 { get; private set; }

    /// <summary>Which entry of the built-in list allowed this version.</summary>
    public string Permission { get; private set; }

    public string TargetsJson { get; private set; }

    public RepositoryRunState State { get; private set; }

    public RepositoryStepKind? Step { get; private set; }

    public string? StepPart { get; private set; }

    public RepositoryRunOutcome? Outcome { get; private set; }

    public string? ReportJson { get; private set; }

    /// <summary>False from the moment something may exist in Docker until its removal was confirmed.</summary>
    public bool ContainersRemoved { get; private set; }

    public JobId? JobId { get; private set; }

    public DateTimeOffset StartedUtc { get; private set; }

    public DateTimeOffset? FinishedUtc { get; private set; }

    public IReadOnlyList<RepositoryTarget> Targets => JsonSerializer.Deserialize<RepositoryTarget[]>(TargetsJson, Json)!;

    public RepositoryRunReport? Report => ReportJson is null ? null : JsonSerializer.Deserialize<RepositoryRunReport>(ReportJson, Json);

    public static RepositoryRun Start(AtlasImport import, string sourceSha256, string permission, IReadOnlyList<RepositoryTarget> targets,
        DateTimeOffset now) => targets.Count is 0 or > RepositoryTargets.Max
            ? throw new DomainException(ErrorCode.InvalidState)
            : new RepositoryRun
            {
                Id = HexId.New(),
                ProjectId = import.ProjectId,
                ImportId = import.Id,
                SourceSha256 = Sha256Hex.Parse(sourceSha256).Value,
                Permission = permission,
                TargetsJson = JsonSerializer.Serialize(targets, Json),
                State = RepositoryRunState.Running,
                ContainersRemoved = true,
                StartedUtc = now,
            };

    public void AttachJob(JobId job) => JobId ??= job;

    /// <summary>Saved before the first container is created, so a crash cannot leave one behind unnoticed.</summary>
    public void EnterDocker()
    {
        if (State != RepositoryRunState.Running)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        ContainersRemoved = false;
    }

    public void Reach(RepositoryStepKind step, string part)
    {
        if (State == RepositoryRunState.Running)
        {
            (Step, StepPart) = (step, part);
        }
    }

    public void Record(RepositoryRunReport report, DateTimeOffset now)
    {
        if (State != RepositoryRunState.Running)
        {
            return;
        }

        var outcome = report.Reason is not null || !report.CleanedUp || !Complete(report) ? RepositoryRunOutcome.Blocked
            : report.Steps.All(s => s.Status == RepositoryStepStatus.Passed) ? RepositoryRunOutcome.Passed : RepositoryRunOutcome.Failed;
        var kept = outcome == RepositoryRunOutcome.Blocked && report.Reason is null ? report with { Reason = "REPORT_INCOMPLETE" } : report;
        (Outcome, ReportJson, ContainersRemoved, State, FinishedUtc) =
            (outcome, JsonSerializer.Serialize(kept, Json), ContainersRemoved || kept.CleanedUp, RepositoryRunState.Recorded, now);
    }

    public void Interrupt(DateTimeOffset now)
    {
        if (State == RepositoryRunState.Running)
        {
            (State, FinishedUtc) = (RepositoryRunState.Interrupted, now);
        }
    }

    public void ConfirmRemoved() => ContainersRemoved = true;

    /// <summary>The safety step passed, and every approved part has each of its steps exactly once and in order.</summary>
    private bool Complete(RepositoryRunReport report)
    {
        var expected = Targets.SelectMany(t => new (RepositoryStepKind Kind, string Part, bool Wanted)[]
        {
            (RepositoryStepKind.Download, t.Name, true), (RepositoryStepKind.Build, t.Name, t.Build), (RepositoryStepKind.Test, t.Name, t.Test),
        }).Where(s => s.Wanted).Select(s => (s.Kind, s.Part))
            .Concat(Targets.Where(t => t.Port is not null).Select(t => (RepositoryStepKind.Start, t.Name)));
        return report.Steps.Count > 0 && report.Steps[0] is { Kind: RepositoryStepKind.Safety, Status: RepositoryStepStatus.Passed } &&
            report.Steps.Skip(1).Select(s => (s.Kind, s.Part)).SequenceEqual(expected);
    }
}
