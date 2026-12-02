using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum SourceSmokeReceiptState
{
    Running,
    Recorded,
    Interrupted,
}

/// <summary>Expected host-owned artifact identity. Syntax alone is not a qualification receipt.</summary>
public sealed record SourceSmokePins(string ImageId, string ArchiveSha256, string RunnerSourceSha256, int SourceFiles)
{
    public bool Valid => ImageId is not null && ImageId.StartsWith("sha256:", StringComparison.Ordinal) &&
        Sha256Hex.IsValid(ImageId[7..]) && Sha256Hex.IsValid(ArchiveSha256) &&
        Sha256Hex.IsValid(RunnerSourceSha256) && SourceFiles is > 0 and <= 100;
}

/// <summary>Exact current scope and source lineage as independently read by the verification module.</summary>
public sealed record SourceSmokeScopeBinding(ProjectId ProjectId, string RunId, string PlanSha256,
    string SourceSha256, string ScopeSha256, string LineageSha256, string ReviewBindingSha256, int SourceFiles);

/// <summary>Internal reservation request. Never an HTTP contract and never execution authority.</summary>
public sealed record SourceSmokeAdmission(string RequestId, string ScopeSha256, string ReviewBindingSha256,
    bool AcceptContainerOnlyBrowserSandbox, SourceSmokePins Pins);

/// <summary>Future trusted adapter observation. No production adapter is registered; tests inject fixture observations.
/// A raw runner report alone cannot supply these independently observed values.</summary>
public sealed record SourceSmokeObservation(string ReceiptId, string ReviewBindingSha256, SourceSmokePins Pins,
    bool CleanupConfirmed, int ExitCode, string ReportJson);

/// <summary>Durable, single-use smoke receipt; all states remain unverified and non-executable.</summary>
public sealed class SourceSmokeReceipt
{
    public static readonly StateMachine<SourceSmokeReceiptState> Transitions = new([
        (SourceSmokeReceiptState.Running, SourceSmokeReceiptState.Recorded),
        (SourceSmokeReceiptState.Running, SourceSmokeReceiptState.Interrupted),
    ]);

    private SourceSmokeReceipt()
    {
        Id = RunId = RequestId = PlanSha256 = SourceSha256 = ScopeSha256 = LineageSha256 =
            ReviewBindingSha256 = ImageId = ArchiveSha256 = RunnerSourceSha256 = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string RunId { get; private set; }

    public string RequestId { get; private set; }

    public string PlanSha256 { get; private set; }

    public string SourceSha256 { get; private set; }

    public string ScopeSha256 { get; private set; }

    public string LineageSha256 { get; private set; }

    public string ReviewBindingSha256 { get; private set; }

    public string ImageId { get; private set; }

    public string ArchiveSha256 { get; private set; }

    public string RunnerSourceSha256 { get; private set; }

    public int SourceFiles { get; private set; }

    public SourceSmokeReceiptState State { get; private set; }

    public string? ReportJson { get; private set; }

    public bool CleanupConfirmed { get; private set; }

    public DateTimeOffset StartedUtc { get; private set; }

    public DateTimeOffset? FinishedUtc { get; private set; }

    public SourceSmokePins Pins => new(ImageId, ArchiveSha256, RunnerSourceSha256, SourceFiles);

    public static SourceSmokeReceipt Reserve(SourceSmokeScopeBinding? current, SourceSmokeAdmission admission, DateTimeOffset now)
    {
        RequireConsent(admission);
        if (current is null || current.ScopeSha256 != admission.ScopeSha256 ||
            current.ReviewBindingSha256 != admission.ReviewBindingSha256 || current.SourceFiles != admission.Pins.SourceFiles ||
            !Sha256Hex.IsValid(current.PlanSha256) || !Sha256Hex.IsValid(current.SourceSha256) ||
            !Sha256Hex.IsValid(current.LineageSha256) || !HexId.IsValid(current.RunId))
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }

        return new SourceSmokeReceipt
        {
            Id = HexId.New(),
            ProjectId = current.ProjectId,
            RunId = current.RunId,
            RequestId = admission.RequestId,
            PlanSha256 = current.PlanSha256,
            SourceSha256 = current.SourceSha256,
            ScopeSha256 = current.ScopeSha256,
            LineageSha256 = current.LineageSha256,
            ReviewBindingSha256 = current.ReviewBindingSha256,
            ImageId = admission.Pins.ImageId,
            ArchiveSha256 = admission.Pins.ArchiveSha256,
            RunnerSourceSha256 = admission.Pins.RunnerSourceSha256,
            SourceFiles = admission.Pins.SourceFiles,
            State = SourceSmokeReceiptState.Running,
            StartedUtc = now,
        };
    }

    public static void RequireConsent(SourceSmokeAdmission admission)
    {
        if (!admission.AcceptContainerOnlyBrowserSandbox)
        {
            throw new DomainException(ErrorCode.SmokeIsolationAckRequired);
        }

        if (!HexId.IsValid(admission.RequestId) || admission.Pins is not { Valid: true })
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (!Sha256Hex.IsValid(admission.ScopeSha256) || !Sha256Hex.IsValid(admission.ReviewBindingSha256))
        {
            throw new DomainException(ErrorCode.SourceScopeChanged);
        }
    }

    public bool Matches(ProjectId projectId, string runId, SourceSmokeAdmission admission) =>
        ProjectId == projectId && RunId == runId && RequestId == admission.RequestId &&
        ScopeSha256 == admission.ScopeSha256 && ReviewBindingSha256 == admission.ReviewBindingSha256 && Pins == admission.Pins;

    public bool IsCurrent(SourceSmokeScopeBinding? current) =>
        State == SourceSmokeReceiptState.Recorded && current is not null &&
        current.ProjectId == ProjectId && current.RunId == RunId && current.PlanSha256 == PlanSha256 &&
        current.SourceSha256 == SourceSha256 && current.ScopeSha256 == ScopeSha256 &&
        current.LineageSha256 == LineageSha256 && current.ReviewBindingSha256 == ReviewBindingSha256 &&
        current.SourceFiles == SourceFiles;

    public void Record(SourceSmokeObservation observation, DateTimeOffset now)
    {
        if (State != SourceSmokeReceiptState.Running)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (observation.ReceiptId != Id || observation.ReviewBindingSha256 != ReviewBindingSha256 || observation.Pins != Pins)
        {
            throw new DomainException(ErrorCode.SmokeEvidenceMismatch);
        }

        var result = SourceSmokeResult.ParseBound(observation.ReportJson, Pins, observation.CleanupConfirmed, observation.ExitCode);
        // Persist only the normalized, non-promoting core, not arbitrary diagnostics or raw host output.
        ReportJson = result.ToWireJson();
        CleanupConfirmed = observation.CleanupConfirmed;
        State = Transitions.Move(State, SourceSmokeReceiptState.Recorded);
        FinishedUtc = now;
    }

    public SourceSmokeResult? Report() => ReportJson is null ? null : SourceSmokeResult.Parse(ReportJson);

    public void Interrupt(DateTimeOffset now)
    {
        if (State == SourceSmokeReceiptState.Running)
        {
            State = Transitions.Move(State, SourceSmokeReceiptState.Interrupted);
            FinishedUtc = now;
        }
    }
}
