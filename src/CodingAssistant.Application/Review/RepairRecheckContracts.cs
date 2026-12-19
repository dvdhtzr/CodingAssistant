using System.Text.Json.Serialization;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Review;

/// <summary>A finding that passed the deterministic gate, keyed by its original review identity.</summary>
public sealed record RepairRecheckItem(string ReviewId, int FindingIndex, string Path, string Severity, string Requirement,
    string Evidence, string Recommendation);

/// <summary>The Lead or QA role's bounded recheck of one origin's gated findings against the repaired files.</summary>
public sealed record RepairRecheckInput(ProjectId ProjectId, AgentRole Role, string Model, string ModelDigest, string ReferenceId,
    string Objective, IReadOnlyList<RepairRecheckItem> Items, IReadOnlyList<EngineeringSourceFile> Files)
{
    public string? ObservationJobId { get; init; }
}

public sealed record RepairRecheckVerdict(string ReviewId, int FindingIndex, string Verdict, string Rationale)
{
    public ObservedAcceptedTransport? ObservedTransport { get; init; }
}

/// <summary>Optional exact ordinary recheck batch provenance; not part of the verdict or authorization.</summary>
public sealed record OrdinaryRecheckObservation(string LeaseId, string Model, string ModelDigest, string ResponseSha256,
    string ReferenceSha256, string SourceSha256, string ChildLineageSha256);

public interface IRepairRechecker
{
    Task<IReadOnlyList<RepairRecheckVerdict>> VerifyAsync(RepairRecheckInput input, CancellationToken cancellation);
}

public sealed record RepairRecheckRequest(bool OwnerAuthorized);

public sealed record RepairRecheckFindingView(string ReviewId, int FindingIndex, string Origin, string Path, string Gate,
    string Verdict, string State,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LineageRecheckReceipt? Receipt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OrdinaryRecheckObservation? Observation = null);

/// <summary>Recheck verdicts for one repair. Returned to the owner only: nothing here closes a finding.</summary>

/// <summary>The durable recheck job's payload: which cycle, and the exact cycle binding it was admitted against.</summary>
public sealed record RepairRecheckJob(string CycleId, string CycleBindingSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildSourceSha256 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChildLineageSha256 = null);

/// <summary>A durable recheck read back by id or as latest. Findings are null until the recheck has completed.</summary>
public sealed record RepairRecheckJobView(string Id, string CycleId, string State, DateTimeOffset CreatedUtc,
    IReadOnlyList<RepairRecheckFindingView>? Findings);

public interface IRepairRecheckStore
{
    /// <summary>Creates the recheck and its job in one transaction, or returns the cycle's existing recheck.</summary>
    Task<(JobId Id, bool Created)> AdmitAsync(ProjectId project, JobId cycle, DateTimeOffset now, CancellationToken cancellation);

    Task<RepairRecheckJobView?> LatestAsync(ProjectId project, JobId cycle, CancellationToken cancellation);

    Task<RepairRecheckJobView> GetAsync(ProjectId project, JobId recheck, CancellationToken cancellation);

    /// <summary>Recaptures the running recheck's exact cycle evidence. Nothing is written.</summary>
    Task<RepairRecheckWork> RequireWorkAsync(ProjectId project, JobId recheck, string? binding, CancellationToken cancellation);

    /// <summary>Writes the verdicts once, while the recheck job is still running with its exact binding.</summary>
    Task CompleteLineageAsync(ProjectId project, JobId recheck, string? binding,
        IReadOnlyList<LineageRecheckSubmission> submissions, DateTimeOffset now, CancellationToken cancellation);

    Task CompleteAsync(ProjectId project, JobId recheck, string? binding, IReadOnlyList<RepairRecheckFindingView> findings,
        DateTimeOffset now, CancellationToken cancellation);
}
