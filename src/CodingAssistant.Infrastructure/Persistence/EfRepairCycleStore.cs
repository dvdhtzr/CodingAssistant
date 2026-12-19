using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner of owner-authorized repair cycles. A cycle is a durable repair job whose payload binding is hash-checked on
/// every read, plus an inherited child engineering run. Pinned evidence (the reviewed parent) is checked without
/// requiring the parent to remain the latest run; the child is required to be latest while it runs.
/// </summary>
internal sealed partial class EfRepairCycleStore(IDbContextFactory<AppDbContext> contexts, IEngineeringStore engineering,
    IAtlasLedger ledger, ICorrectiveQualificationAdmissionGate? correctiveGate = null) : IRepairCycleStore
{
    private const int HistoryLimit = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record PinnedEvidence(LeadReviewRun Review, VerificationSource Source, RepairProposalSnapshot Snapshot);

    public Task<RepairCycleView?> LatestAsync(ProjectId project, CancellationToken cancellation) =>
        TransactionAsync<RepairCycleView?>(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var job = await context.Jobs.AsNoTracking().Where(j => j.ProjectId == project && j.Kind == RepairCycleHandler.JobKind)
                .OrderByDescending(j => j.CreatedUtc).ThenByDescending(j => j.Id).FirstOrDefaultAsync(cancellation);
            return job is null ? null : await ViewAsync(context, project, job, cancellation);
        }, cancellation);

    public Task<RepairCycleView> GetAsync(ProjectId project, JobId cycle, CancellationToken cancellation) =>
        TransactionAsync(async context => await ViewAsync(context, project,
            await FindJobAsync(context, project, cycle, cancellation), cancellation), cancellation);

    public Task<RepairCycleWork> RequireWorkAsync(ProjectId project, JobId cycle, string? binding, CancellationToken cancellation) =>
        TransactionAsync(async context => await RequireAsync(context, project, cycle, binding, cancellation), cancellation);

    public async Task CompleteAsync(ProjectId project, JobId cycle, string? binding, EngineeringChangeSet changes,
        string responseSha256, DateTimeOffset now, CancellationToken cancellation)
    {
        // Recapture the job, inherited child, pinned proposal, accepted lease and revocable grant in the
        // same transaction as the source/provenance/Atlas save. No authorization read/write gap.
        await TransactionAsync(async context =>
        {
            var work = await RequireAsync(context, project, cycle, binding, cancellation);
            var stored = work.Binding;
            if (stored.StagedProtocol is not null)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var workItem = RepairCycleBinding.WorkItemIdFor(stored.ProposalId);
            var lease = await AcceptedLeaseAsync(context, project, EngineeringRunState.ReferenceFor(stored.ChildRunId, workItem),
                work, responseSha256, cancellation);
            var sequence = (await context.AtlasLedger.Where(e => e.RunId == stored.ChildRunId)
                .MaxAsync(e => (int?)e.Sequence, cancellation) ?? 0) + 1;
            var (before, after) = work.Child.CompleteRepair(workItem, stored.ParentSourceSha256, stored.AuthorizedPaths,
                changes, lease, now);
            var entry = ledger.Next(stored.ChildRunId, sequence, workItem, before, after, now);
            await EfEngineeringStore.SaveWithLedgerAsync(context, work.Child, entry, ErrorCode.InvalidState, cancellation);
            return true;
        }, cancellation);
    }

    public async Task StopAsync(ProjectId project, JobId cycle, bool interrupted, ErrorCode error, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var childRun = await ChildRunIdAsync(project, cycle, cancellation);
        await engineering.UpdateAsync(project, childRun, (state, _) =>
        {
            if (interrupted)
            {
                state.Interrupt(restart: true, now);
            }
            else
            {
                state.Finish(success: false, error.Code, now);
            }

            return (true, (AtlasLedgerEntry?)null);
        }, cancellation);
    }

    private async Task<RepairCycleWork> RequireAsync(AppDbContext context, ProjectId project, JobId cycle, string? binding,
        CancellationToken cancellation)
    {
        var job = await FindJobAsync(context, project, cycle, cancellation);
        if (job.State != JobState.Running || binding is null || job.BindingSha256 != binding)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var stored = Read(job).Binding;
        if (stored.Digest() != job.BindingSha256 || stored.ProjectId != project.Value)
        {
            throw new DomainException(ErrorCode.SourceChanged); // The stored authorization was altered.
        }

        var child = await EfEngineeringStore.LoadAsync(context, project, stored.ChildRunId, cancellation);
        if (child.Run.JobId != cycle || child.Run.Status != EngineeringRunStatus.Running ||
            child.Run.Phase != EngineeringRunState.RepairPendingPhase || child.Run.Model != stored.Model)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (await LatestRunIdAsync(context, project, cancellation) != child.Run.Id)
        {
            throw new DomainException(ErrorCode.StaleSourceRun);
        }

        child.RequireBinding();
        if (child.Run.PlanSha256 != stored.PlanSha256 || child.Run.SpecificationSha256 != stored.SpecificationSha256 ||
            child.Run.ArchitectureSha256 != stored.ArchitectureSha256)
        {
            throw new DomainException(ErrorCode.StaleImplementationPlan);
        }

        // The child must still hold exactly the inherited parent source, and the parent must still be the reviewed one.
        var inherited = await context.EngineeringSourceInheritance.AsNoTracking()
            .SingleOrDefaultAsync(i => i.RunId == child.Run.Id, cancellation);
        if (inherited is not { Kind: SourceInheritanceKind.Repair } || inherited.ParentRunId != stored.ParentRunId ||
            inherited.SourceSha256 != stored.ParentSourceSha256 || child.SourceFingerprint() != stored.ParentSourceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var parent = await EfEngineeringVerificationReader.ReadAsync(context, project, stored.ParentRunId, cancellation);
        if (parent.LineageSha256 != stored.ParentLineageSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var proposal = await context.RepairProposals.AsNoTracking().SingleOrDefaultAsync(p => p.ProjectId == project &&
            p.Id == stored.ProposalId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (proposal.SnapshotSha256 != stored.ProposalSha256 || proposal.TriageSha256 != stored.TriageSha256 ||
            proposal.Revision != stored.TriageRevision)
        {
            throw new DomainException(ErrorCode.SourceChanged); // Triage changed after authorization.
        }

        var pinned = await PinnedAsync(context, proposal, cancellation);
        var candidates = proposal.CandidatePaths();
        if (stored.AuthorizedPaths.Any(path => !candidates.Contains(path, StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (stored.DelegatedOrigin is { } origin)
        {
            DelegatedRepairGrantBinding grantBinding;
            if (origin.Lineage is not null)
            {
                var lineage = await EfLineageRepairStore.FindAsync(context, project, origin.GrantId, cancellation);
                lineage.RequireConsumed(cycle.Value, stored);
                await LineageRepairEvidence.RequireRootAsync(context, lineage, cancellation);
                grantBinding = await LineageGrantAsync(context, lineage, origin.SessionId, pinned.Source, cancellation);
            }
            else
            {
                var grant = await EfDelegatedRepairGrantStore.FindAsync(context, project, origin.SessionId, origin.GrantId, cancellation);
                grant.RequireConsumed(cycle.Value, origin.AdmissionSha256);
                grantBinding = grant.Binding();
            }

            var recaptured = await CaptureDelegatedAsync(context, grantBinding, proposal, pinned, stored.AuthorizedPaths,
                JobId.Parse(origin.DecisionId), beforeAdmission: false, cancellation);
            if ((recaptured with { Lineage = origin.Lineage }) != origin)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        if (stored.StagedProtocol is not null)
        {
            if (stored.StagedProtocol != StagedRepairProtocol.Version || stored.DelegatedOrigin is not null ||
                child.Run.Strategy != RepairStrategies.Primary || job.Attempt != 1 || job.MaxAttempts != 1)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            StagedRepairProtocol.RequireEligible(child.Sources, stored.AuthorizedPaths, child.Planning.Architecture.StaticWeb);
            await RequireStagedSuccessorAsync(context, project, stored, cancellation);
        }

        if (child.Planning.Specification?.Content.StartsWith(BoundedSourceDiagnostic.SpecificationPrefix, StringComparison.Ordinal) == true)
        {
            if (!BoundedSourceDiagnostic.CorrectiveProfile(child) || correctiveGate is null ||
                stored.DelegatedOrigin?.Lineage is null || stored.StagedProtocol is not null || stored.Successor is not null)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            await correctiveGate.RequireCurrentRepairAsync(context, child, stored, cycle, cancellation);
        }

        var decisions = proposal.Decisions();
        var findings = pinned.Snapshot.Findings
            .Where(f => stored.AuthorizedPaths.Contains(f.Reference.Path, StringComparer.Ordinal) &&
                decisions.Any(d => d.IssueId == f.IssueId && d.Path == f.Reference.Path &&
                    d.FindingIndex == f.Reference.FindingIndex && d.Classification == "ImplementationDefect"))
            .Select(f => f.Finding).ToArray();
        var projectRow = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        return new RepairCycleWork(stored, child, projectRow.Objective, findings);
    }

    /// <summary>
    /// Re-derives the reviewed proposal from its exact review evidence without requiring the parent to be the latest run
    /// (the repair child is). Historical evidence integrity is checked; no new write grant is created.
    /// </summary>
    private static async Task<PinnedEvidence> PinnedAsync(AppDbContext context, RepairProposal proposal, CancellationToken cancellation)
    {
        await EfDelegatedTriageStore.RequireReceiptsAsync(context, proposal, cancellation);
        var snapshot = proposal.Snapshot();
        var role = snapshot.Origin switch
        {
            "LeadSoftwareEngineer" => AgentRole.LeadSoftwareEngineer,
            "QaEngineer" => AgentRole.QaEngineer,
            _ => throw new DomainException(ErrorCode.InvalidState),
        };
        var review = await EfLeadReviewStore.FindAsync(context, proposal.ProjectId, proposal.ReviewId, role, cancellation);
        if (review.State != LeadReviewState.Reviewed || review.RunId != snapshot.RunId || review.SourceSha256 != snapshot.SourceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var source = await EfEngineeringVerificationReader.ReadAsync(context, proposal.ProjectId, review.RunId, cancellation);
        source.State.RequireBinding();
        if (!source.State.HasReviewableSource || source.LineageSha256 is null || source.LineageSha256 != review.LineageSha256 ||
            source.State.SourceFingerprint() != snapshot.SourceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        IReadOnlyList<FindingOccurrence> occurrences;
        if (role == AgentRole.LeadSoftwareEngineer)
        {
            var reports = review.Reports();
            if (!await EfLeadReviewStore.CurrentAsync(context, review, role, reports, cancellation, source, pinnedParent: true))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            occurrences = EngineeringIssueProjection.Lead(review.Id.Value, reports, current: true, latest: true);
        }
        else
        {
            var reports = review.QaReports();
            if (!await EfLeadReviewStore.CurrentAsync(context, review, role, reports, cancellation, source, pinnedParent: true))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            occurrences = EngineeringIssueProjection.Qa(review.Id.Value, reports, current: true, latest: true);
        }

        var rebuilt = RepairProposal.Create(proposal.ProjectId, review, role, source.State, occurrences, proposal.CreatedUtc);
        if (rebuilt.SnapshotSha256 != proposal.SnapshotSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return new PinnedEvidence(review, source, snapshot);
    }

    private static async Task<string?> LatestStrategyAsync(AppDbContext context, string? latest, CancellationToken cancellation) =>
        latest is null ? null : await context.EngineeringRuns.AsNoTracking().Where(r => r.Id == latest)
            .Select(r => r.Strategy).SingleOrDefaultAsync(cancellation);

    private static async Task<JobId?> ReplayAsync(AppDbContext context, ProjectId project, string proposalId, string[] paths,
        string? latest, string? stagedProtocol, CancellationToken cancellation)
    {
        var jobs = await context.Jobs.AsNoTracking().Where(j => j.ProjectId == project && j.Kind == RepairCycleHandler.JobKind)
            .OrderByDescending(j => j.CreatedUtc).ThenByDescending(j => j.Id).Take(HistoryLimit + 1).ToListAsync(cancellation);
        if (jobs.Count > HistoryLimit)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        foreach (var job in jobs.Where(j => j.State is JobState.Queued or JobState.Admitted or JobState.Running or JobState.Succeeded))
        {
            var binding = Read(job).Binding;
            if (binding.DelegatedOrigin is null && binding.ProposalId == proposalId && binding.ChildRunId == latest &&
                binding.AuthorizedPaths.SequenceEqual(paths, StringComparer.Ordinal))
            {
                if (binding.Digest() != job.BindingSha256 || binding.StagedProtocol != stagedProtocol || binding.Successor is not null)
                {
                    throw new DomainException(ErrorCode.IdempotencyConflict);
                }

                return job.Id;
            }
        }

        return null;
    }

    private static async Task<string?> LatestRunIdAsync(AppDbContext context, ProjectId project, CancellationToken cancellation) =>
        await context.EngineeringRuns.Where(r => r.ProjectId == project)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);

    /// <summary>The one accepted Software Engineer lease that proves this exact repair response (read-only).</summary>
    private static async Task<AcceptedInference> AcceptedLeaseAsync(AppDbContext context, ProjectId project, string reference, RepairCycleWork work,
        string responseSha256, CancellationToken cancellation)
    {
        var stored = work.Binding;
        var leases = await context.InferenceLeases.Where(l => l.ProjectId == project && l.Role == AgentRole.SoftwareEngineer &&
            l.ReferenceId == reference && l.Model == stored.Model && l.ModelDigest == stored.ModelDigest &&
            l.SourceSha256 == stored.ParentSourceSha256 && l.ResponseSha256 == responseSha256 &&
            l.State == InferenceLeaseState.ResponseAccepted && l.StartedUtc >= work.Child.Run.CreatedUtc)
            .Take(2).ToListAsync(cancellation);
        if (leases.Count != 1)
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }

        var lease = leases[0];
        return new AcceptedInference(lease.Id, lease.ReferenceId, lease.Model, lease.SourceSha256, lease.ModelDigest!,
            lease.ResponseSha256!);
    }

    private async Task<string> ChildRunIdAsync(ProjectId project, JobId cycle, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return Read(await FindJobAsync(context, project, cycle, cancellation)).Binding.ChildRunId;
    }

    private async Task<RepairCycleView> ViewAsync(AppDbContext context, ProjectId project, Job job, CancellationToken cancellation)
    {
        var stored = Read(job).Binding;
        if (stored.Digest() != job.BindingSha256 || stored.ProjectId != project.Value)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var child = await EfEngineeringStore.LoadAsync(context, project, stored.ChildRunId, cancellation);
        var latest = await LatestRunIdAsync(context, project, cancellation);
        var delegatedCurrent = false;
        if (stored.DelegatedOrigin is not null && child.Run.Status == EngineeringRunStatus.Running)
        {
            try
            {
                // RequireAsync accepts running jobs only. Queued/admitted work has no current write authority.
                _ = await RequireAsync(context, project, job.Id, job.BindingSha256, cancellation);
                delegatedCurrent = true;
            }
            catch (DomainException)
            {
                // Historical status remains readable after revocation or stale authority.
            }
        }

        return new RepairCycleView(job.Id.Value, project.Value, child.Run.Id, stored.ParentRunId, stored.ProposalId, stored.Model,
            stored.AuthorizedPaths, stored.ParentSourceSha256, child.SourceFingerprint(), job.State.ToString(),
            child.Run.Status.ToString(), child.Run.Phase, child.Run.ErrorCode, job.BindingSha256 ?? "", job.CreatedUtc,
            latest == child.Run.Id, stored.DelegatedOrigin?.GrantId, delegatedCurrent, stored.StagedProtocol);
    }

    private static async Task<Job> FindJobAsync(AppDbContext context, ProjectId project, JobId cycle, CancellationToken cancellation) =>
        await context.Jobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == cycle && j.ProjectId == project &&
            j.Kind == RepairCycleHandler.JobKind, cancellation) ?? throw new DomainException(ErrorCode.NotFound);

    private static RepairCycleJob Read(Job job) =>
        JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, Json) ?? throw new DomainException(ErrorCode.InvalidState);

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        try
        {
            var value = await action(context);
            await transaction.CommitAsync(cancellation);
            return value;
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }
}
