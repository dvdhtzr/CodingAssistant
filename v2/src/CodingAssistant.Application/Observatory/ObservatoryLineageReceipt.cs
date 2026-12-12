using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

/// <summary>Metadata-only historical readback. Neither receipt grants current authority or closes a finding.</summary>
public sealed record ObservatoryLineageHandoff(string ReceiptSha256, string PreviousSessionId, string ChildSessionId,
    int Admission);

public sealed record ObservatoryLineageReceipt(string JobId, string RepairJobId, string LeaseId, string Role, string Model,
    string ReferenceSha256, string ModelDigest, string ResponseSha256, string BindingSha256, string VerdictsSha256,
    string ProposalSha256, string ParentRunId, string ParentSourceSha256, string ParentLineageSha256,
    string ChildRunId, string ChildSourceSha256, string ChildLineageSha256, string Verdict,
    string JobState, ObservatoryLineageHandoff? Handoff)
{
    public string Status => "PersistedStaticRecheck";
}

public interface IObservatoryLineageReader
{
    Task<ObservatoryLineageReceipt?> ReadAsync(ProjectId project, JobId jobId, string leaseId, CancellationToken cancellation);
    Task<ObservatoryOrdinaryRecheckReceipt?> ReadOrdinaryAsync(ProjectId project, JobId jobId, string leaseId, CancellationToken cancellation);
}

/// <summary>One persisted batch of ordinary static rechecks; no path, rationale, or issue closure.</summary>
public sealed record ObservatoryOrdinaryRecheckReceipt(string JobId, string RepairJobId, string LeaseId, string Role,
    string Model, string ReferenceSha256, string ModelDigest, string ResponseSha256, string SourceSha256,
    string LineageSha256, string VerdictsSha256, string JobState, IReadOnlyList<ObservatoryRecheckOccurrence> Findings)
{
    public string Status => "PersistedStaticRecheck";
}

public sealed record ObservatoryRecheckOccurrence(string ReviewId, int FindingIndex, string PathSha256, string Verdict);
