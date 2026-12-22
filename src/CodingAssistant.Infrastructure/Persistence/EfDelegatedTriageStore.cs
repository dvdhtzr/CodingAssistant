using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class EfDelegatedTriageStore(IDbContextFactory<AppDbContext> contexts, TimeProvider clock) : IDelegatedTriageStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<CollaborationDecisionAdmission> AdmitAsync(ProjectId project, string sessionId, StartDelegatedTriageRequest request,
        string model, string digest, CancellationToken cancellation) => TransactionAsync(async db =>
        {
            await EfRepairProposalStore.RequireNoActiveSourceCoordinationAsync(db, project, cancellation);
            var session = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
            session.RequireAwaitingDecision(request.ExpectedRevision);
            if (session.BindingSha256 != request.BindingSha256)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            var id = HexId.Require(request.RequestId);
            var history = await HistoryAsync(db, project, cancellation);
            var previous = history.SingleOrDefault(e => e.Binding.Binding.RequestId == id);
            if (previous is not null)
            {
                var binding = previous.Binding.Binding;
                if (binding.SessionId != sessionId || binding.SessionRevision != request.ExpectedRevision ||
                    binding.SessionBindingSha256 != request.BindingSha256 || binding.ProposalId != request.ProposalId ||
                    binding.ProposalSha256 != request.ProposalSha256 || binding.TriageSha256 != request.TriageSha256 ||
                    binding.TriageRevision != request.TriageRevision || binding.Finding.Path != request.Path ||
                    binding.Finding.FindingIndex != request.FindingIndex)
                {
                    throw new DomainException(ErrorCode.IdempotencyConflict);
                }

                return new CollaborationDecisionAdmission(previous.Job.Id, false);
            }

            if (history.Count >= DelegatedTriageService.MaxPerProject ||
                history.Count(e => e.Binding.Binding.SessionId == sessionId) >= DelegatedTriageService.MaxPerSession)
            {
                throw new DomainException(ErrorCode.ProjectSizeLimit);
            }

            if (await db.Jobs.AnyAsync(j => j.ProjectId == project &&
                (j.Kind == DelegatedTriageService.JobKind || j.Kind == CollaborationDecisionService.JobKind) &&
                (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation))
            {
                throw new DomainException(ErrorCode.BuildBusy);
            }

            var captured = await DelegatedTriageEvidence.CaptureAsync(db, session, id, HexId.Require(request.ProposalId),
                request.Path!, request.FindingIndex, cancellation);
            var scope = captured.Binding;
            if (scope.ProposalSha256 != request.ProposalSha256 || scope.TriageSha256 != request.TriageSha256 ||
                scope.TriageRevision != request.TriageRevision)
            {
                throw new DomainException(ErrorCode.StaleRevision);
            }

            var jobBinding = new DelegatedTriageJob(scope, ModelName.Require(model), Sha256Hex.Parse(digest).Value,
                Sha256Hex.Of(captured.EvidenceJson).Value);
            var payload = JsonSerializer.Serialize(jobBinding, Json);
            var now = clock.GetUtcNow();
            var job = Job.Create(DelegatedTriageService.JobKind, project, payload, Sha256Hex.Of(payload), 1, now);
            db.Jobs.Add(job);
            db.ActivityEvents.Add(ActivityEvent.Create(project, "JobQueued", now, new ActivityDetails(
                ReferenceType: "Job", ReferenceId: job.Id.Value,
                PayloadJson: JsonSerializer.Serialize(new { kind = job.Kind, attempt = job.Attempt }))));
            await db.SaveChangesAsync(cancellation);
            return new CollaborationDecisionAdmission(job.Id, true);
        }, cancellation);

    public Task<DelegatedTriageWork> RequireAsync(JobContext job, bool running, CancellationToken cancellation) =>
        TransactionAsync(async db =>
        {
            var (_, binding, captured) = await RequireCurrentAsync(db, job, running, cancellation);
            return new DelegatedTriageWork(binding, captured.EvidenceJson, captured.Proposal, captured.Source);
        }, cancellation);

    public async Task CommitAsync(JobContext work, AcceptedAgentReply reply, CancellationToken cancellation)
    {
        await TransactionAsync(async db =>
        {
            var (job, binding, captured) = await RequireCurrentAsync(db, work, true, cancellation);
            if (reply.ModelDigest != binding.ModelDigest || reply.ResponseSha256 != Sha256Hex.Of(reply.Text).Value ||
                !await AcceptedAsync(db, job, binding, reply.LeaseId, reply.ResponseSha256, cancellation))
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            var proposal = DelegatedTriageReply.Parse(binding.Binding, captured.Proposal, captured.Source, reply.Text);
            var receipt = DelegatedTriageReceipt.Create(proposal, job.Id.Value, reply.LeaseId, binding.Model,
                binding.ModelDigest, reply.ResponseSha256);
            var now = clock.GetUtcNow();
            _ = captured.Proposal.ClassifyDelegated(proposal, receipt, now);
            db.ActivityEvents.Add(ActivityEvent.Create(binding.Binding.Source.ProjectId, "RepairFindingClassified", now,
                new ActivityDetails(ActivityActor.TechnicalLead, ReferenceType: "RepairProposal",
                    ReferenceId: captured.Proposal.Id, ReferenceSequence: captured.Proposal.Revision,
                    SourceSha256: binding.Binding.Source.SourceSha256, Model: binding.Model, Origin: ActivityOrigin.AgentProposal,
                     PayloadJson: JsonSerializer.Serialize(new
                     {
                         leaseId = reply.LeaseId,
                         reply.ModelDigest,
                         reply.ResponseSha256,
                     }))));
            await db.SaveChangesAsync(cancellation);
            return true;
        }, cancellation);
    }

    public Task<IReadOnlyList<DelegatedTriageView>> ListAsync(ProjectId project, string sessionId, CancellationToken cancellation) =>
        TransactionAsync<IReadOnlyList<DelegatedTriageView>>(async db =>
        {
            _ = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
            var result = new List<DelegatedTriageView>();
            foreach (var entry in (await HistoryAsync(db, project, cancellation)).Where(e => e.Binding.Binding.SessionId == sessionId))
            {
                var binding = entry.Binding.Binding;
                var proposal = await EfRepairProposalStore.FindAsync(db, project, binding.ProposalId, cancellation);
                var decision = proposal.Decisions().SingleOrDefault(d => d.Delegated?.JobId == entry.Job.Id.Value);
                if (decision?.Delegated is { } receipt)
                {
                    await RequireReceiptAsync(db, proposal, receipt, cancellation);
                }

                result.Add(new(entry.Job.Id.Value, binding.RequestId, binding.ProposalId, binding.Finding.Path,
                    binding.Finding.FindingIndex, entry.Job.State.ToString(), entry.Job.ErrorCode, decision));
            }

            return result;
        }, cancellation);

    public Task<AdaptiveRemediationView> PlanAsync(ProjectId project, string sessionId, string proposalId,
        CancellationToken cancellation) => TransactionAsync(async db =>
        {
            var session = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
            var proposal = await EfRepairProposalStore.FindAsync(db, project, proposalId, cancellation);
            await EfRepairProposalStore.RequireCurrentProposalAsync(db, proposal, cancellation);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, session.RunId, cancellation);
            var delegation = await EfDelegationStore.LoadAsync(db, project, cancellation);
            var current = CollaborationBinding.Capture(source.State, source.LineageSha256, source.LatestSource, delegation);
            var plan = AdaptiveRemediationPlan.Build(session, current, source.State, proposal);
            return new AdaptiveRemediationView(plan, plan.Digest());
        }, cancellation);

    public async Task<IReadOnlyList<JobId>> PendingAsync(ProjectId project, string sessionId, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        _ = await EfCollaborationStore.FindAsync(db, project, sessionId, cancellation);
        return (await HistoryAsync(db, project, cancellation)).Where(e => e.Binding.Binding.SessionId == sessionId &&
            e.Job.State is JobState.Queued or JobState.Admitted or JobState.Running).Select(e => e.Job.Id).ToArray();
    }

    internal static async Task RequireReceiptsAsync(AppDbContext db, RepairProposal proposal, CancellationToken cancellation)
    {
        foreach (var receipt in proposal.Decisions().Select(d => d.Delegated).OfType<DelegatedTriageReceipt>())
        {
            await RequireReceiptAsync(db, proposal, receipt, cancellation);
        }
    }

    private static async Task RequireReceiptAsync(AppDbContext db, RepairProposal proposal, DelegatedTriageReceipt receipt,
        CancellationToken cancellation)
    {
        var jobId = JobId.Parse(receipt.JobId);
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.Id == jobId && j.ProjectId == proposal.ProjectId &&
            j.Kind == DelegatedTriageService.JobKind, cancellation) ?? throw new DomainException(ErrorCode.SourceChanged);
        var binding = Read(job, proposal.ProjectId);
        var session = await EfCollaborationStore.FindAsync(db, proposal.ProjectId, receipt.Binding.SessionId, cancellation);
        if (session.Binding() != receipt.Binding.Source || session.BindingSha256 != receipt.Binding.SessionBindingSha256 ||
            session.Revision < receipt.Binding.SessionRevision)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        // A committed decision survives a crash before the runner records Succeeded. It is not re-executed.
        if (job.Attempt != 1 || binding.Binding != receipt.Binding || binding.Model != receipt.Model ||
            binding.ModelDigest != receipt.ModelDigest ||
            !await AcceptedAsync(db, job, binding, receipt.LeaseId, receipt.ResponseSha256, cancellation))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    private static Task<bool> AcceptedAsync(AppDbContext db, Job job, DelegatedTriageJob binding, string leaseId,
        string responseHash, CancellationToken cancellation)
    {
        var reference = binding.Binding.ReferenceId();
        return db.InferenceLeases.AnyAsync(l => l.Id == leaseId && l.ProjectId == job.ProjectId &&
            l.Role == AgentRole.TechnicalLead && l.ReferenceId == reference &&
            l.SourceSha256 == binding.Binding.Source.SourceSha256 && l.Model == binding.Model &&
            l.ModelDigest == binding.ModelDigest && l.ResponseSha256 == responseHash &&
            l.State == InferenceLeaseState.ResponseAccepted && l.StartedUtc >= job.CreatedUtc, cancellation);
    }

    private static async Task<(Job Job, DelegatedTriageJob Binding, DelegatedTriageEvidence.Captured Captured)> RequireCurrentAsync(
        AppDbContext db, JobContext work, bool running, CancellationToken cancellation)
    {
        var project = work.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
        await EfRepairProposalStore.RequireNoActiveSourceCoordinationAsync(db, project, cancellation);
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == work.Id &&
            j.Kind == DelegatedTriageService.JobKind, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        if (job.State != (running ? JobState.Running : JobState.Queued) || job.Attempt != (running ? 1 : 0) ||
            job.Attempt != work.Attempt || job.Kind != work.Kind || job.PayloadJson != work.PayloadJson ||
            job.BindingSha256 != work.BindingSha256 || job.MaxAttempts != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var binding = Read(job, project);
        var scope = binding.Binding;
        var session = await EfCollaborationStore.FindAsync(db, project, scope.SessionId, cancellation);
        session.RequireAwaitingDecision(scope.SessionRevision);
        var captured = await DelegatedTriageEvidence.CaptureAsync(db, session, scope.RequestId, scope.ProposalId,
            scope.Finding.Path, scope.Finding.FindingIndex, cancellation);
        if (captured.Binding != scope || Sha256Hex.Of(captured.EvidenceJson).Value != binding.EvidenceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return (job, binding, captured);
    }

    private sealed record Entry(Job Job, DelegatedTriageJob Binding);

    private static async Task<IReadOnlyList<Entry>> HistoryAsync(AppDbContext db, ProjectId project, CancellationToken cancellation)
    {
        var jobs = await db.Jobs.AsNoTracking().Where(j => j.ProjectId == project && j.Kind == DelegatedTriageService.JobKind)
            .OrderBy(j => j.CreatedUtc).ThenBy(j => j.Id).Take(DelegatedTriageService.MaxPerProject + 1).ToListAsync(cancellation);
        if (jobs.Count > DelegatedTriageService.MaxPerProject)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return jobs.Select(j => new Entry(j, Read(j, project))).ToArray();
    }

    private static DelegatedTriageJob Read(Job job, ProjectId project)
    {
        var binding = JsonSerializer.Deserialize<DelegatedTriageJob>(job.PayloadJson, Json)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (Sha256Hex.Of(job.PayloadJson).Value != job.BindingSha256 || binding.Binding.Source.ProjectId != project ||
            !ModelName.IsValidLocal(binding.Model) || !Sha256Hex.IsValid(binding.ModelDigest) ||
            !Sha256Hex.IsValid(binding.EvidenceSha256))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return binding;
    }

    private async Task<T> TransactionAsync<T>(Func<AppDbContext, Task<T>> action, CancellationToken cancellation)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        try
        {
            var result = await action(db);
            await transaction.CommitAsync(cancellation);
            return result;
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }
}
