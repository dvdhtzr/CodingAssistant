using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfRepairCycleStore
{
    public Task<RepairCycleAdmission> AdmitAsync(ProjectId project, RepairCycleRequest request, string model, string modelDigest,
        DateTimeOffset now, CancellationToken cancellation)
    {
        if (!request.OwnerAuthorized)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return AdmitCoreAsync(project, request, null, null, model, modelDigest, now, cancellation);
    }

    public Task<RepairCycleAdmission> AdmitDelegatedAsync(ProjectId project, string sessionId, DelegatedRepairRequest request,
        string model, string modelDigest, DateTimeOffset now, CancellationToken cancellation) =>
        AdmitCoreAsync(project, new RepairCycleRequest(request.ProposalId, request.ProposalSha256, request.Paths, false),
            sessionId, request, model, modelDigest, now, cancellation);

    private Task<RepairCycleAdmission> AdmitCoreAsync(ProjectId project, RepairCycleRequest request,
        string? sessionId, DelegatedRepairRequest? delegated, string model, string modelDigest, DateTimeOffset now,
        CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            await EfRepairProposalStore.RequireNoActiveSourceCoordinationAsync(context, project, cancellation);
            var proposal = await context.RepairProposals.SingleOrDefaultAsync(p => p.ProjectId == project &&
                p.Id == request.ProposalId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            if (proposal.SnapshotSha256 != request.ProposalSha256)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            var input = new AdmissionInput(context, project, request, sessionId, delegated, proposal,
                RequirePaths(request.Paths), model, modelDigest);
            var strategy = request.Strategy ?? RepairStrategies.Primary;
            RequireStagedRequest(input, strategy);
            var latest = await LatestRunIdAsync(context, project, cancellation);
            var successor = await SuccessorAsync(input, latest, cancellation);
            var authority = await AuthorityAsync(input, cancellation);
            if (authority.Replay is { } earlier)
            {
                return earlier;
            }

            strategy = authority.Convergence?.NextStrategy ?? strategy;

            // An exact replay of the current cycle returns it; it creates no second run or job.
            if (successor is null && delegated is null && await LatestStrategyAsync(context, latest, cancellation) == strategy &&
                await ReplayAsync(context, project, proposal.Id, input.Paths, latest, request.StagedProtocol, cancellation) is { } replay)
            {
                return new RepairCycleAdmission(replay, false);
            }

            // Admission is only for the proposal's own run, so a superseded parent can never authorize a write.
            if (successor is null && latest != proposal.RunId)
            {
                throw new DomainException(ErrorCode.StaleSourceRun);
            }

            return await QueueRepairAsync(input, authority, successor, latest, strategy, now, cancellation);
        }, cancellation);

    /// <summary>Checks the reviewed parent, then saves the child run, its job and the used authority together.</summary>
    private async Task<RepairCycleAdmission> QueueRepairAsync(AdmissionInput input, RepairAuthority authority,
        StagedRepairSuccessor? successor, string? latestRunId, string strategy, DateTimeOffset now, CancellationToken cancellation)
    {
        var (context, project, request, _, delegated, proposal, paths, model, modelDigest) = input;
        var (grant, lineage, convergence, _) = authority;
        var pinned = await RequireClassifiedAsync(input, cancellation);
        var parent = await EfEngineeringStore.LoadAsync(context, project, proposal.RunId, cancellation);
        var bounded = RequireParent(input, parent, lineage, successor);
        var origin = await DelegatedOriginAsync(input, authority, pinned, cancellation);

        // Only the exact, freshly authorized zero-write failed sibling exception above permits the
        // historical reviewed parent to seed a new child. No change to the prior run or job.
        var child = EngineeringRunState.AdmitRepair(parent, successor is null ? latestRunId : parent.Run.Id,
            parent.SourceFingerprint(), model, now, strategy);
        var snapshot = pinned.Snapshot;
        var binding = new RepairCycleBinding(project.Value, proposal.Id, proposal.SnapshotSha256, proposal.TriageSha256,
            proposal.Revision, snapshot.ReviewId, snapshot.ReportsSha256, snapshot.ReviewBindingSha256, snapshot.Origin,
            parent.Run.Id, parent.SourceFingerprint(), snapshot.LineageSha256, child.Run.Id, parent.Run.PlanSha256,
            parent.Run.SpecificationSha256, parent.Run.ArchitectureSha256, paths, model, modelDigest, origin,
            request.StagedProtocol, successor);
        if (successor is not null)
        {
            await RequireStagedSuccessorAsync(context, project, binding, cancellation);
        }

        var job = Job.Create(RepairCycleHandler.JobKind, project, JsonSerializer.Serialize(new RepairCycleJob(binding), Json),
            Sha256Hex.Parse(binding.Digest()), 1, now);
        if (bounded)
        {
            await correctiveGate!.RequireAndConsumeRepairAsync(context, parent, lineage!, binding, job.Id, cancellation);
        }

        grant?.Consume(job.Id.Value, origin!.AdmissionSha256, now);
        lineage?.Consume(convergence!, job.Id.Value, binding, strategy, origin!.SessionId, origin.SessionRevision);
        child.AttachJob(job.Id);
        context.AddRange(child.Added);
        ActivityLog.Append(context, child.Activity);
        JobTable.AddQueued(context, job, now);
        ActivityLog.Append(context, ActivityEvent.Create(project, "RepairRequested", now,
            new ActivityDetails(delegated is null ? ActivityActor.HumanOwner : ActivityActor.TechnicalLead,
                ReferenceType: "RepairProposal", ReferenceId: proposal.Id,
                SourceSha256: snapshot.SourceSha256)));
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(ErrorCode.BuildBusy); // The one active run per project.
        }

        return new RepairCycleAdmission(job.Id, true);
    }

    private static async Task<PinnedEvidence> RequireClassifiedAsync(AdmissionInput input, CancellationToken cancellation)
    {
        var pinned = await PinnedAsync(input.Context, input.Proposal, cancellation);
        if (input.Proposal.Decisions().Count != pinned.Snapshot.Findings.Count)
        {
            throw new DomainException(ErrorCode.InvalidState); // Every finding must be classified first.
        }

        var candidates = input.Proposal.CandidatePaths();
        if (input.Paths.Any(path => !candidates.Contains(path, StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.InvalidInput); // Candidate paths are advisory until authorized.
        }

        return pinned;
    }

    /// <summary>Checks that the parent run may be repaired. True if it is a bounded diagnostic run, whose one repair is limited.</summary>
    private bool RequireParent(AdmissionInput input, EngineeringRunState parent, LineageRepairAuthorization? lineage,
        StagedRepairSuccessor? successor)
    {
        var bounded = parent.Planning.Specification?.Content.StartsWith(BoundedSourceDiagnostic.SpecificationPrefix, StringComparison.Ordinal) == true;
        if (bounded && (!BoundedSourceDiagnostic.CorrectiveProfile(parent) ||
            correctiveGate is null || lineage is null || input.Delegated is not { Lineage: true } ||
            input.Request.StagedProtocol is not null || successor is not null))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (parent.Run.Status == EngineeringRunStatus.Running)
        {
            throw new DomainException(ErrorCode.BuildBusy);
        }

        if (input.Request.StagedProtocol is not null)
        {
            StagedRepairProtocol.RequireEligible(parent.Sources, input.Paths, parent.Planning.Architecture.StaticWeb);
        }

        return bounded;
    }
}
