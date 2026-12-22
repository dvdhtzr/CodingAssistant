using System.Text.Json.Serialization;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Collaboration;

/// <summary>Host-selected operational work. The digest binds the current coordination epoch, accepted
/// investigation, exact approved assignment, proposal and scope. It is not a write grant.</summary>
public sealed record LineageContinuationIntent(string AuthorizationId, string AuthorizationSha256, int Admission,
    string HandoffSha256, string SessionId, int SessionRevision, string SessionBindingSha256,
    string ProposalId, string ProposalSha256, string TriageSha256, int TriageRevision,
    string InvestigationSha256, string AssignmentRunId, long AssignmentSequence, string WorkItemId,
    string Strategy, IReadOnlyList<string> Paths,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LineageConcern>? AdditionalConcerns = null)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
    public string RequestId() => Digest()[..HexId.Length];
}

public sealed record LineageContinuationView(string State, string? Reason, string? IntentSha256, string? DecisionId)
{
    public bool SourceWriteAuthorized => false;
    public bool Verified => false;
    public bool ExecutionEnabled => false;
}

public interface ILineageContinuationStore
{
    Task<LineageContinuationIntent?> PrepareAsync(ProjectId project, JobId predecessor, CancellationToken cancellation);
    Task<DelegatedRepairRequest?> ReadDecisionAsync(ProjectId project, JobId decision, CancellationToken cancellation);
}

/// <summary>Only successful durable predecessors may advance. No loop, retries or recovery replay in memory:
/// every next decision and repair is a separate bounded, persisted job.</summary>
public sealed class LineageContinuationService(ILineageContinuationStore store, CollaborationDecisionService decisions,
    LineageRepairService repairs)
{
    internal async Task AdvanceAsync(ProjectId project, JobId predecessor, CancellationToken cancellation)
    {
        var intent = await store.PrepareAsync(project, predecessor, cancellation);
        if (intent is not null)
        {
            _ = await decisions.StartAsync(project, intent.SessionId,
                new(intent.RequestId(), intent.SessionRevision, intent.SessionBindingSha256, intent.AssignmentSequence),
                cancellation);
        }
    }

    internal async Task AdmitAfterDecisionAsync(ProjectId project, JobId decision, string sessionId, CancellationToken cancellation)
    {
        var request = await store.ReadDecisionAsync(project, decision, cancellation);
        if (request is not null)
        {
            _ = await repairs.AdmitAsync(project, sessionId, request, cancellation);
        }
    }
}
