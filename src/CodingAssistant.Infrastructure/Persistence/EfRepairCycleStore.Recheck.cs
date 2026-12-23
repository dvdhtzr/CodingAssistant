using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Read-only recheck evidence for a succeeded repair; shares the store's exact pinned-review rules.</summary>
internal sealed partial class EfRepairCycleStore
{
    public Task<RepairRecheckWork> RequireRecheckAsync(ProjectId project, JobId cycle, CancellationToken cancellation) =>
        TransactionAsync(context => RequireRecheckInTransactionAsync(context, project, cycle, cancellation), cancellation);

    internal static async Task RequirePinnedProposalAsync(AppDbContext context, RepairProposal proposal,
        CancellationToken cancellation) => _ = await PinnedAsync(context, proposal, cancellation);

    internal static async Task<RepairRecheckWork> RequireRecheckInTransactionAsync(AppDbContext context, ProjectId project,
        JobId cycle, CancellationToken cancellation)
    {
        var job = await FindJobAsync(context, project, cycle, cancellation);
        if (job.State != JobState.Succeeded)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var stored = Read(job).Binding;
        if (stored.Digest() != job.BindingSha256 || stored.ProjectId != project.Value)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var child = await EfEngineeringStore.LoadAsync(context, project, stored.ChildRunId, cancellation);
        if (child.Run.JobId != cycle || child.Run.Status != EngineeringRunStatus.Generated ||
            child.Run.Phase != EngineeringRunState.RepairSourceGeneratedPhase)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (await LatestRunIdAsync(context, project, cancellation) != child.Run.Id)
        {
            throw new DomainException(ErrorCode.StaleSourceRun);
        }

        var lineage = await EfEngineeringVerificationReader.ReadAsync(context, project, child.Run.Id, cancellation);
        if (lineage.LineageSha256 is null)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var proposal = await context.RepairProposals.AsNoTracking().SingleOrDefaultAsync(p => p.ProjectId == project &&
            p.Id == stored.ProposalId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (stored.DelegatedOrigin is { Lineage: not null } origin)
        {
            var authority = await EfLineageRepairStore.FindAsync(context, project, origin.GrantId, cancellation);
            authority.RequireConsumed(cycle.Value, stored);
            await LineageRepairEvidence.RequireRootAsync(context, authority, cancellation);
            if (proposal.SnapshotSha256 != stored.ProposalSha256 || proposal.TriageSha256 != stored.TriageSha256 ||
                proposal.Revision != stored.TriageRevision)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        if (stored.StagedProtocol is not null && (stored.StagedProtocol != StagedRepairProtocol.Version ||
            stored.DelegatedOrigin is not null || proposal.SnapshotSha256 != stored.ProposalSha256 ||
            proposal.TriageSha256 != stored.TriageSha256 || proposal.Revision != stored.TriageRevision))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        await RequireStagedSuccessorAsync(context, project, stored, cancellation);
        var pinned = await PinnedAsync(context, proposal, cancellation);
        if (stored.DelegatedOrigin is { Lineage: { Admission: > 1 } } continuation)
        {
            var authority = await EfLineageRepairStore.FindAsync(context, project, continuation.GrantId, cancellation);
            var grant = await LineageGrantAsync(context, authority, continuation.SessionId, pinned.Source, cancellation);
            var recaptured = await CaptureDelegatedAsync(context, grant, proposal, pinned, stored.AuthorizedPaths,
                JobId.Parse(continuation.DecisionId), beforeAdmission: false, cancellation);
            if ((recaptured with { Lineage = continuation.Lineage }) != continuation)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
        // The owner's classification travels with the finding. A finding the owner judged not to be a
        // defect, with a reason, is handled: no model is asked about it again. A classification the Technical
        // Lead made under a grant is not the owner's answer, so it does not travel.
        var decisions = proposal.Decisions();
        var findings = pinned.Snapshot.Findings
            .Select(f => new RepairRecheckFinding(f.Reference.ReviewId, f.Reference.FindingIndex, f.Finding,
                decisions.SingleOrDefault(d => d.IssueId == f.IssueId && d.Path == f.Reference.Path &&
                    d.FindingIndex == f.Reference.FindingIndex && d.Delegated is null)?.Classification))
            .ToArray();
        var projectRow = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        return new RepairRecheckWork(stored, child, projectRow.Objective, findings, lineage.LineageSha256);
    }
}
