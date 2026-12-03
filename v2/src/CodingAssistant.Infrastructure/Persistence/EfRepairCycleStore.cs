using System.Text.Json;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Engineering;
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

/// <summary>
/// Owner of owner-authorized repair cycles. A cycle is a durable repair job whose payload binding is hash-checked on
/// every read, plus an inherited child engineering run. Pinned evidence (the reviewed parent) is checked without
/// requiring the parent to remain the latest run; the child is required to be latest while it runs.
/// </summary>
internal sealed partial class EfRepairCycleStore(IDbContextFactory<AppDbContext> contexts, IEngineeringStore engineering,
    IAtlasLedger ledger) : IRepairCycleStore
{
    private const int HistoryLimit = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record PinnedEvidence(LeadReviewRun Review, VerificationSource Source, RepairProposalSnapshot Snapshot);

    public Task<RepairCycleAdmission> AdmitAsync(ProjectId project, RepairCycleRequest request, string model, string modelDigest,
        DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            _ = await EfProjectStore.FindAsync(context, project, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            var proposal = await context.RepairProposals.SingleOrDefaultAsync(p => p.ProjectId == project &&
                p.Id == request.ProposalId, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
            if (proposal.SnapshotSha256 != request.ProposalSha256)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            var paths = request.Paths!.OrderBy(p => p, StringComparer.Ordinal).ToArray();
            var strategy = request.Strategy ?? RepairStrategies.Primary;
            var latest = await LatestRunIdAsync(context, project, cancellation);

            // An exact replay of the current cycle returns it; it creates no second run or job.
            if (await LatestStrategyAsync(context, latest, cancellation) == strategy &&
                await ReplayAsync(context, project, proposal.Id, paths, latest, cancellation) is { } replay)
            {
                return new RepairCycleAdmission(replay, false);
            }

            // Admission is only for the proposal's own run, so a superseded parent can never authorize a write.
            if (latest != proposal.RunId)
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

            var parent = await EfEngineeringStore.LoadAsync(context, project, latest!, cancellation);
            if (parent.Run.Status == EngineeringRunStatus.Running)
            {
                throw new DomainException(ErrorCode.BuildBusy);
            }

            var child = EngineeringRunState.AdmitRepair(parent, latest, parent.SourceFingerprint(), model, now, strategy);
            var snapshot = pinned.Snapshot;
            var binding = new RepairCycleBinding(project.Value, proposal.Id, proposal.SnapshotSha256, proposal.TriageSha256,
                proposal.Revision, snapshot.ReviewId, snapshot.ReportsSha256, snapshot.ReviewBindingSha256, snapshot.Origin,
                parent.Run.Id, parent.SourceFingerprint(), snapshot.LineageSha256, child.Run.Id, parent.Run.PlanSha256,
                parent.Run.SpecificationSha256, parent.Run.ArchitectureSha256, paths, model, modelDigest);
            var job = Job.Create(RepairCycleHandler.JobKind, project, JsonSerializer.Serialize(new RepairCycleJob(binding), Json),
                Sha256Hex.Parse(binding.Digest()), 1, now);
            child.AttachJob(job.Id);
            context.Jobs.Add(job);
            context.AddRange(child.Added);
            context.ActivityEvents.AddRange(child.Activity);
            context.ActivityEvents.Add(ActivityEvent.Create(project, "JobQueued", now,
                new ActivityDetails(ReferenceType: "Job", ReferenceId: job.Id.Value,
                    PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
            context.ActivityEvents.Add(ActivityEvent.Create(project, "RepairRequested", now,
                new ActivityDetails(ActivityActor.HumanOwner, ReferenceType: "RepairProposal", ReferenceId: proposal.Id,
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
        var work = await RequireWorkAsync(project, cycle, binding, cancellation);
        var stored = work.Binding;
        var workItem = RepairCycleBinding.WorkItemIdFor(stored.ProposalId);
        var lease = await AcceptedLeaseAsync(project, EngineeringRunState.ReferenceFor(stored.ChildRunId, workItem), work,
            responseSha256, cancellation);

        // The save re-reads the child inside its own transaction; a cancellation recorded since then makes it refuse.
        await engineering.UpdateAsync(project, stored.ChildRunId, (state, sequence) =>
        {
            var (before, after) = state.CompleteRepair(workItem, stored.ParentSourceSha256, stored.AuthorizedPaths, changes,
                lease, now);
            return (true, ledger.Next(stored.ChildRunId, sequence, workItem, before, after, now));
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

    private static async Task<RepairCycleWork> RequireAsync(AppDbContext context, ProjectId project, JobId cycle, string? binding,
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

        var findings = pinned.Snapshot.Findings
            .Where(f => stored.AuthorizedPaths.Contains(f.Reference.Path, StringComparer.Ordinal))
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
        string? latest, CancellationToken cancellation)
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
            if (binding.ProposalId == proposalId && binding.ChildRunId == latest &&
                binding.AuthorizedPaths.SequenceEqual(paths, StringComparer.Ordinal))
            {
                return job.Id;
            }
        }

        return null;
    }

    private static async Task<string?> LatestRunIdAsync(AppDbContext context, ProjectId project, CancellationToken cancellation) =>
        await context.EngineeringRuns.Where(r => r.ProjectId == project)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);

    /// <summary>The one accepted Software Engineer lease that proves this exact repair response (read-only).</summary>
    private async Task<AcceptedInference> AcceptedLeaseAsync(ProjectId project, string reference, RepairCycleWork work,
        string responseSha256, CancellationToken cancellation)
    {
        var stored = work.Binding;
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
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

    private static async Task<RepairCycleView> ViewAsync(AppDbContext context, ProjectId project, Job job, CancellationToken cancellation)
    {
        var stored = Read(job).Binding;
        var child = await EfEngineeringStore.LoadAsync(context, project, stored.ChildRunId, cancellation);
        var latest = await LatestRunIdAsync(context, project, cancellation);
        return new RepairCycleView(job.Id.Value, project.Value, child.Run.Id, stored.ParentRunId, stored.ProposalId, stored.Model,
            stored.AuthorizedPaths, stored.ParentSourceSha256, child.SourceFingerprint(), job.State.ToString(),
            child.Run.Status.ToString(), child.Run.Phase, child.Run.ErrorCode, job.BindingSha256 ?? "", job.CreatedUtc,
            latest == child.Run.Id);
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
