using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Collaboration;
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

            if (request.Paths is not { Count: >= 1 and <= RepairCycleService.MaxRepairFiles } requestedPaths ||
                requestedPaths.Distinct(StringComparer.Ordinal).Count() != requestedPaths.Count ||
                requestedPaths.Any(path => !SourceRules.IsSafePath(path)))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            var paths = requestedPaths.OrderBy(p => p, StringComparer.Ordinal).ToArray();
            var strategy = request.Strategy ?? RepairStrategies.Primary;
            if (request.StagedProtocol is not null && (request.StagedProtocol != StagedRepairProtocol.Version ||
                delegated is not null || !request.OwnerAuthorized || strategy != RepairStrategies.Primary || paths.Length < 2 ||
                request.TriageSha256 != proposal.TriageSha256 || request.TriageRevision != proposal.Revision))
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            var latest = await LatestRunIdAsync(context, project, cancellation);
            StagedRepairSuccessor? successor = null;
            if (request.FailedCycleId is not null || request.SuccessorConfirmation is not null)
            {
                if (delegated is not null || request.StagedProtocol != StagedRepairProtocol.Version ||
                    request.FailedCycleId is null || request.SuccessorConfirmation is null)
                {
                    throw new DomainException(ErrorCode.InvalidInput);
                }

                var prior = await CaptureStagedSuccessorAsync(context, project, JobId.Parse(request.FailedCycleId), cancellation);
                successor = prior.Origin;
                if (request.SuccessorConfirmation != successor.Confirmation() || prior.Binding.ChildRunId != latest ||
                    prior.Binding.ProposalId != proposal.Id || prior.Binding.ProposalSha256 != proposal.SnapshotSha256 ||
                    prior.Binding.TriageSha256 != proposal.TriageSha256 || prior.Binding.TriageRevision != proposal.Revision ||
                    prior.Binding.Model != model || prior.Binding.ModelDigest != modelDigest ||
                    !prior.Binding.AuthorizedPaths.SequenceEqual(paths, StringComparer.Ordinal) ||
                    await context.Jobs.CountAsync(job => job.ProjectId == project && job.Kind == RepairCycleHandler.JobKind, cancellation) != 1)
                {
                    throw new DomainException(ErrorCode.ApprovalMismatch);
                }
            }

            DelegatedRepairAuthorization? grant = null;
            LineageRepairAuthorization? lineage = null;
            LineageConvergenceDecision? convergence = null;
            if (delegated is { Lineage: true })
            {
                lineage = await EfLineageRepairStore.FindAsync(context, project, HexId.Require(delegated.GrantId), cancellation);
                if (lineage.ApprovalSha256 != delegated.GrantSha256 ||
                    proposal.TriageSha256 != delegated.TriageSha256 || proposal.Revision != delegated.TriageRevision)
                {
                    throw new DomainException(ErrorCode.ApprovalMismatch);
                }

                var approval = lineage.Approval();
                var entries = lineage.Admissions();
                // Exact historical replay returns the same job, never refunds or reuses a budget slot.
                foreach (var consumed in entries.Where(e => e.SessionId == sessionId))
                {
                    var prior = await FindJobAsync(context, project, JobId.Parse(consumed.JobId), cancellation);
                    var previous = Read(prior).Binding;
                    if (previous.Digest() != consumed.BindingSha256 || prior.BindingSha256 != consumed.BindingSha256 ||
                        previous.DelegatedOrigin?.Lineage?.AuthoritySha256 != lineage.ApprovalSha256)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    if (previous.DelegatedOrigin!.DecisionId == delegated.DecisionId && previous.ProposalId == proposal.Id &&
                        previous.TriageSha256 == proposal.TriageSha256 && previous.AuthorizedPaths.SequenceEqual(paths, StringComparer.Ordinal))
                    {
                        return new RepairCycleAdmission(prior.Id, false);
                    }

                    throw new DomainException(ErrorCode.DelegationNotAuthorized);
                }

                await LineageRepairEvidence.RequireRootAsync(context, lineage, cancellation);
                convergence = await LineageRepairEvidence.ReadAsync(context, lineage, cancellation);
                if (convergence.State != "Ready" || convergence.NextStrategy is null || convergence.RemainingAdmissions < 1)
                {
                    throw new DomainException(ErrorCode.DelegationNotAuthorized);
                }

                if (entries.Count == 0)
                {
                    if (lineage.RootSessionId != sessionId || approval.ProposalId != proposal.Id ||
                        approval.ProposalSha256 != proposal.SnapshotSha256 || approval.TriageSha256 != proposal.TriageSha256 ||
                        approval.TriageRevision != proposal.Revision)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }
                }
                else
                {
                    var handoff = await LineageCoordinationEpochStore.ReadCurrentAsync(context, lineage, convergence, cancellation);
                    if (handoff is null || handoff.ChildSessionId != sessionId)
                    {
                        throw new DomainException(ErrorCode.DelegationNotAuthorized);
                    }

                    var session = await EfCollaborationStore.FindAsync(context, project, sessionId!, cancellation);
                    var (decision, _) = await DelegatedReviewEvidence.ReadDecisionAsync(context, session,
                        JobId.Parse(delegated.DecisionId), cancellation);
                    if (decision.Continuation is not { } intent || intent.AuthorizationId != lineage.Id ||
                        intent.AuthorizationSha256 != lineage.ApprovalSha256 || intent.Admission != entries.Count + 1 ||
                        intent.ProposalId != proposal.Id || intent.ProposalSha256 != proposal.SnapshotSha256 ||
                        intent.TriageSha256 != proposal.TriageSha256 || intent.TriageRevision != proposal.Revision ||
                        intent.Strategy != convergence.NextStrategy || !intent.Paths.SequenceEqual(paths, StringComparer.Ordinal))
                    {
                        throw new DomainException(ErrorCode.DelegationNotAuthorized);
                    }

                    await EfLineageContinuationStore.RequireAsync(context, session, intent, cancellation);
                }

                strategy = convergence.NextStrategy;
            }
            else if (delegated is not null)
            {
                grant = await EfDelegatedRepairGrantStore.FindAsync(context, project, sessionId!, HexId.Require(delegated.GrantId), cancellation);
                if (grant.BindingSha256 != delegated.GrantSha256 || proposal.TriageSha256 != delegated.TriageSha256 ||
                    proposal.Revision != delegated.TriageRevision)
                {
                    throw new DomainException(ErrorCode.ApprovalMismatch);
                }

                _ = grant.Binding();
                // Consumed grants are history, never a second write admission, even after a failed attempt.
                if (grant.ConsumedJobId is { } previous)
                {
                    var prior = await FindJobAsync(context, project, JobId.Parse(previous), cancellation);
                    var priorBinding = Read(prior).Binding;
                    if (priorBinding.Digest() != prior.BindingSha256 ||
                        priorBinding.DelegatedOrigin is not { } origin || origin.GrantId != grant.Id ||
                        origin.GrantSha256 != grant.BindingSha256 || origin.SessionId != sessionId ||
                        origin.DecisionId != delegated.DecisionId || origin.AdmissionSha256 != grant.AdmissionSha256 ||
                        priorBinding.ProposalId != proposal.Id || priorBinding.TriageSha256 != proposal.TriageSha256 ||
                        !priorBinding.AuthorizedPaths.SequenceEqual(paths, StringComparer.Ordinal))
                    {
                        throw new DomainException(ErrorCode.IdempotencyConflict);
                    }

                    return new RepairCycleAdmission(prior.Id, false);
                }

                grant.RequireUnused();
            }

            // An exact replay of the current cycle returns it; it creates no second run or job.
            if (successor is null && delegated is null && await LatestStrategyAsync(context, latest, cancellation) == strategy &&
                await ReplayAsync(context, project, proposal.Id, paths, latest, request.StagedProtocol, cancellation) is { } replay)
            {
                return new RepairCycleAdmission(replay, false);
            }

            // Admission is only for the proposal's own run, so a superseded parent can never authorize a write.
            if (successor is null && latest != proposal.RunId)
            {
                throw new DomainException(ErrorCode.StaleSourceRun);
            }

            var pinned = await PinnedAsync(context, proposal, cancellation);
            if (proposal.Decisions().Count != pinned.Snapshot.Findings.Count)
            {
                throw new DomainException(ErrorCode.InvalidState); // Every finding must be classified first.
            }

            var candidates = proposal.CandidatePaths();
            if (paths.Any(path => !candidates.Contains(path, StringComparer.Ordinal)))
            {
                throw new DomainException(ErrorCode.InvalidInput); // Candidate paths are advisory until authorized.
            }

            var parent = await EfEngineeringStore.LoadAsync(context, project, proposal.RunId, cancellation);
            var bounded = parent.Planning.Specification?.Content.StartsWith(CodingAssistant.Application.Engineering.BoundedSourceDiagnostic.SpecificationPrefix, StringComparison.Ordinal) == true;
            if (bounded && (!CodingAssistant.Application.Engineering.BoundedSourceDiagnostic.CorrectiveProfile(parent) ||
                correctiveGate is null || lineage is null || delegated is not { Lineage: true } ||
                request.StagedProtocol is not null || successor is not null))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            if (parent.Run.Status == EngineeringRunStatus.Running)
            {
                throw new DomainException(ErrorCode.BuildBusy);
            }

            if (request.StagedProtocol is not null)
            {
                StagedRepairProtocol.RequireEligible(parent.Sources, paths, parent.Planning.Architecture.StaticWeb);
            }

            DelegatedRepairOrigin? delegatedOrigin = null;
            if (grant is not null)
            {
                delegatedOrigin = await CaptureDelegatedAsync(context, grant.Binding(), proposal, pinned, paths,
                    JobId.Parse(delegated!.DecisionId!), beforeAdmission: true, cancellation);
            }

            if (lineage is not null)
            {
                var lineageBinding = await LineageGrantAsync(context, lineage, sessionId!, pinned.Source, cancellation);
                delegatedOrigin = (await CaptureDelegatedAsync(context, lineageBinding, proposal, pinned, paths,
                    JobId.Parse(delegated!.DecisionId!), beforeAdmission: true, cancellation)) with
                {
                    Lineage = new LineageRepairOrigin(lineage.ApprovalSha256, lineage.Admissions().Count + 1),
                };
            }

            // Only the exact, freshly authorized zero-write failed sibling exception above permits the
            // historical reviewed parent to seed a new child. No change to the prior run or job.
            var child = EngineeringRunState.AdmitRepair(parent, successor is null ? latest : parent.Run.Id,
                parent.SourceFingerprint(), model, now, strategy);
            var snapshot = pinned.Snapshot;
            var binding = new RepairCycleBinding(project.Value, proposal.Id, proposal.SnapshotSha256, proposal.TriageSha256,
                proposal.Revision, snapshot.ReviewId, snapshot.ReportsSha256, snapshot.ReviewBindingSha256, snapshot.Origin,
                parent.Run.Id, parent.SourceFingerprint(), snapshot.LineageSha256, child.Run.Id, parent.Run.PlanSha256,
                parent.Run.SpecificationSha256, parent.Run.ArchitectureSha256, paths, model, modelDigest, delegatedOrigin, request.StagedProtocol, successor);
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

            if (grant is not null)
            {
                grant.Consume(job.Id.Value, delegatedOrigin!.AdmissionSha256, now);
            }

            if (lineage is not null)
            {
                lineage.Consume(convergence!, job.Id.Value, binding, strategy, delegatedOrigin!.SessionId, delegatedOrigin.SessionRevision);
            }

            child.AttachJob(job.Id);
            context.Jobs.Add(job);
            context.AddRange(child.Added);
            context.ActivityEvents.AddRange(child.Activity);
            context.ActivityEvents.Add(ActivityEvent.Create(project, "JobQueued", now,
                new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                    PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
            context.ActivityEvents.Add(ActivityEvent.Create(project, "RepairRequested", now,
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
        }, cancellation);
}
