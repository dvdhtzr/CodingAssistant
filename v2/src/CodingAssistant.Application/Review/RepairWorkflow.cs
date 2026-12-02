using CodingAssistant.Application.Activity;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

public sealed record CreateRepairProposalRequest(string? QaReviewId, string? LeadReviewId = null);

public sealed record ClassifyRepairFindingRequest(string? ProposalSha256, int ExpectedRevision, string? Path,
    int Index, string? Classification, string? Rationale);

public sealed record RepairProposalView(string Id, RepairProposalSnapshot Snapshot, string ProposalSha256,
    string TriageSha256, int Revision, DateTimeOffset CreatedUtc, bool Current,
    IReadOnlyList<RepairTriageDecision> Decisions, IReadOnlyList<string> CandidatePaths)
{
    public string State => Decisions.Count == Snapshot.Findings.Count ? "Classified" : "NeedsTriage";

    public bool SourceWriteAuthorized => false;

    public bool ExecutionEnabled => false;
}

public sealed record EngineeringIssueTriage(string ProposalId, string ReviewId, bool Current, RepairTriageDecision Decision);

public sealed record EngineeringIssueEntry(EngineeringIssue Issue, IReadOnlyList<EngineeringIssueTriage> Triage);

public sealed record EngineeringIssuePage(string ProjectId, string? RunId, string? SourceSha256, string? PlanSha256,
    bool CurrentSource, IReadOnlyList<EngineeringIssueEntry> Issues)
{
    public bool Verified => false;
}

public interface IRepairProposalStore
{
    Task<EngineeringIssuePage> IssuesAsync(ProjectId project, string? runId, CancellationToken cancellation);

    Task<RepairProposalView> ProposeAsync(ProjectId project, CreateRepairProposalRequest request, DateTimeOffset now,
        CancellationToken cancellation);

    Task<RepairProposalView?> LatestAsync(ProjectId project, CancellationToken cancellation);

    Task<RepairProposalView> GetAsync(ProjectId project, string proposalId, CancellationToken cancellation);

    Task<RepairProposalView> ClassifyAsync(ProjectId project, string proposalId, ClassifyRepairFindingRequest request,
        DateTimeOffset now, CancellationToken cancellation);
}

public sealed class RepairProposalService(IRepairProposalStore store, IActivityNotifier notifier, TimeProvider clock)
{
    public Task<EngineeringIssuePage> IssuesAsync(ProjectId project, string? runId, CancellationToken cancellation)
    {
        if (runId is not null)
        {
            _ = HexId.Require(runId);
        }

        return store.IssuesAsync(project, runId, cancellation);
    }

    public async Task<RepairProposalView> ProposeAsync(ProjectId project, CreateRepairProposalRequest request,
        CancellationToken cancellation)
    {
        if ((request.QaReviewId is null) == (request.LeadReviewId is null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = HexId.Require(request.QaReviewId ?? request.LeadReviewId);
        var proposal = await store.ProposeAsync(project, request, clock.GetUtcNow(), cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
        return proposal;
    }

    public Task<RepairProposalView?> LatestAsync(ProjectId project, CancellationToken cancellation) =>
        store.LatestAsync(project, cancellation);

    public Task<RepairProposalView> GetAsync(ProjectId project, string proposalId, CancellationToken cancellation) =>
        store.GetAsync(project, HexId.Require(proposalId), cancellation);

    public async Task<RepairProposalView> ClassifyAsync(ProjectId project, string proposalId,
        ClassifyRepairFindingRequest request, CancellationToken cancellation)
    {
        var result = await store.ClassifyAsync(project, HexId.Require(proposalId), request, clock.GetUtcNow(), cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
        return result;
    }
}
