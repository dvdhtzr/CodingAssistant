using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfLeadReviewStore : ICoordinationLeadAdmissionStore
{

    // Internal reservation only. A fresh committed result is not permission to dispatch
    // until the coordinated review execution and terminal receipt boundaries are complete.
    public Task<CoordinatedLeadReservation> ReserveCoordinatedLeadAsync(ProjectId projectId, string grantId,
        int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation, AgentRole role = AgentRole.LeadSoftwareEngineer) =>
        TransactionAsync(context => ReserveReviewAsync(context, projectId, grantId, revision, grantSha256, pins, now, role,
            cancellation), cancellation);

    internal static async Task<CoordinatedLeadReservation> ReserveReviewAsync(AppDbContext context, ProjectId projectId,
        string grantId, int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        AgentRole role, CancellationToken cancellation)
    {
        if (context.Database.CurrentTransaction is null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var operation = ReviewOperation(role);
        var (grant, predecessor, binding, history) = await PrepareReviewAsync(context, projectId, grantId,
            revision, grantSha256, pins, now, role, cancellation);
        var existing = history.SingleOrDefault(i => i.Operation == operation);
        if (existing is not null)
        {
            await RequireLeadReservationAsync(context, grant, predecessor, binding, existing, cancellation, role);
            return new CoordinatedLeadReservation(JobId.Parse(existing.JobId), binding.Digest(role), false);
        }

        if (history.Count != (role == AgentRole.QaEngineer ? 2 : 1) ||
            await context.Jobs.AnyAsync(j => j.ProjectId == projectId &&
                (j.State == JobState.Queued || j.State == JobState.Admitted || j.State == JobState.Running), cancellation) ||
            await context.InferenceLeases.AnyAsync(l => l.ProjectId == projectId &&
                l.State == InferenceLeaseState.Active, cancellation) ||
            await ForRole(context, projectId, role).AnyAsync(r => r.RunId == binding.RunId, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }

        var review = await AddReviewAsync(context, projectId, binding, role,
            now, cancellation, coordinated: true);
        var intentBinding = new CoordinationIntentBinding(1, projectId.Value, grant.Id, grant.Revision,
            grant.BindingSha256, operation, predecessor.ResultSha256!,
            binding.Digest(role), review.Id.Value, role, binding.Model, binding.ModelDigest, null);
        CoordinationHistory.RequireAvailable(grant, history, intentBinding, now);
        var intent = CoordinationIntent.Reserve(grant, intentBinding, now);
        context.CoordinationIntents.Add(intent);
        ActivityLog.Append(context, ActivityEvent.Create(projectId, ReviewEvent(role, "Reserved"), now,
            new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: intent.Id,
                SourceSha256: binding.SourceSha256, Model: binding.Model,
                PayloadJson: ReservationPayload(intentBinding))));
        await context.SaveChangesAsync(cancellation);
        return new CoordinatedLeadReservation(review.Id, binding.Digest(role), true);
    }

    // Re-read rather than trust a caller's supplied job, model or predecessor.
    public Task<LeadReviewBinding> RequireCoordinatedLeadAsync(JobContext supplied, bool queued,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context => (await RequireLeadCurrentAsync(context, supplied, queued, pins, now,
            cancellation)).Binding, cancellation);

    public async Task RequireRoundAsync(CoordinationLeadRound round, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            await RequireLeadRoundAsync(context, round, pins, now, cancellation);
            return true;
        }, cancellation);
    }

    internal static async Task RequireLeadRoundAsync(AppDbContext context, CoordinationLeadRound round,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation)
    {
        var current = await RequireLeadCurrentAsync(context, round.Job, false, pins, now, cancellation);
        if (round.Binding != current.Binding || !SourceRules.IsSafePath(round.Path) ||
            !current.Source.State.Sources.Any(f => f.Path == round.Path && f.Sha256 == round.FileSha256 &&
                Sha256Hex.Of(f.Content).Value == f.Sha256))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    internal static async Task<(CoordinationGrant Grant, CoordinationIntent Intent, LeadReviewBinding Binding,
        LeadReviewRun Review, VerificationSource Source)> RequireLeadCurrentAsync(AppDbContext context, JobContext supplied,
        bool queued, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation,
        bool completed = false)
    {
        if (context.Database.CurrentTransaction is null || (queued && completed))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var project = supplied.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var requested = supplied.Payload<LeadReviewBinding>();
        var origin = requested.CoordinationOrigin ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var role = SourceReviewRoles.FromJobKind(supplied.Kind);
        if (!origin.MatchesRole(role))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var (grant, predecessor, expected, history) = await PrepareReviewAsync(context, project, origin.GrantId,
            origin.GrantRevision, origin.GrantSha256, pins, now, role, cancellation);
        var intent = history.SingleOrDefault(i => i.Operation == ReviewOperation(role))
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var job = await RequireLeadReservationAsync(context, grant, predecessor, expected, intent, cancellation, role);
        var review = await FindAsync(context, project, job.Id, role, cancellation);
        if ((!completed && history.Count != (role == AgentRole.QaEngineer ? 3 : 2)) || requested != expected || job.Id != supplied.Id || job.Kind != supplied.Kind ||
            job.PayloadJson != supplied.PayloadJson || job.BindingSha256 != supplied.BindingSha256 ||
            job.Attempt != supplied.Attempt || job.Attempt != (queued ? 0 : 1) ||
            (completed ? job.State is not (JobState.Running or JobState.Succeeded) :
                job.State != (queued ? JobState.Queued : JobState.Running)) ||
            intent.State != (completed ? CoordinationIntentState.Succeeded : CoordinationIntentState.Reserved) ||
            review.State != (completed ? LeadReviewState.Reviewed : LeadReviewState.Running))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (!queued && !completed)
        {
            _ = intent.RequireReserved(grant, job.Id.Value, job.Attempt, now);
        }

        var source = await CaptureAsync(context, project, expected.RunId, cancellation);
        return (grant, intent, expected, review, source);
    }

    private static CoordinationOperation ReviewOperation(AgentRole role) => role switch
    {
        AgentRole.LeadSoftwareEngineer => CoordinationOperation.LeadReview,
        AgentRole.QaEngineer => CoordinationOperation.QaReview,
        _ => throw new DomainException(ErrorCode.DelegationNotAuthorized),
    };

    private static string ReviewEvent(AgentRole role, string suffix) =>
        "Coordination" + SourceReviewRoles.Prefix(role) + "Review" + suffix;

    private static async Task<(CoordinationGrant Grant, CoordinationIntent Predecessor, LeadReviewBinding Binding,
        List<CoordinationIntent> History)> PrepareReviewAsync(AppDbContext context, ProjectId project, string grantId,
        int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        AgentRole role, CancellationToken cancellation)
    {
        var prepared = await PrepareLeadAsync(context, project, grantId, revision, grantSha256, pins, now, cancellation);
        if (role == AgentRole.LeadSoftwareEngineer)
        {
            return prepared;
        }

        if (role != AgentRole.QaEngineer)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var lead = prepared.History.SingleOrDefault(i => i.Operation == CoordinationOperation.LeadReview)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(lead.JobId) &&
            j.ProjectId == project, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        if (lead.State != CoordinationIntentState.Succeeded || job.State != JobState.Succeeded ||
            job.Kind != SourceReviewRoles.JobKind(AgentRole.LeadSoftwareEngineer) || job.Attempt != 1 ||
            !Sha256Hex.IsValid(lead.ResultSha256))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var request = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
        await RequireLeadTerminalReceiptAsync(context, request, pins, lead.ResultSha256!, now, cancellation);
        var leadBinding = DelegatedReviewEvidence.ReadReviewBinding(job, AgentRole.LeadSoftwareEngineer);
        if (leadBinding != prepared.Binding)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var pin = prepared.Grant.Binding().Models.Single(m => m.Role == AgentRole.QaEngineer);
        var origin = prepared.Binding.CoordinationOrigin! with
        {
            LeadIntentId = lead.Id,
            LeadJobId = lead.JobId,
            LeadResultSha256 = lead.ResultSha256,
        };
        return (prepared.Grant, lead, prepared.Binding with
        {
            Model = pin.Name,
            ModelDigest = pin.Digest,
            CoordinationOrigin = origin,
        }, prepared.History);
    }

    private static async Task<(CoordinationGrant Grant, CoordinationIntent Predecessor, LeadReviewBinding Binding,
        List<CoordinationIntent> History)> PrepareLeadAsync(AppDbContext context, ProjectId project, string grantId,
        int revision, string grantSha256, IReadOnlyList<CoordinationModel> pins, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == project &&
            g.Id == grantId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var approved = grant.RequireApproved(revision, grantSha256, now);
        if (approved.Phase != CoordinationPhase.SourceAndReview || !approved.Models.SequenceEqual(pins))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var history = await context.CoordinationIntents.Where(i => i.ProjectId == project && i.GrantId == grantId)
            .ToListAsync(cancellation);
        var predecessor = history.SingleOrDefault(i => i.Operation == CoordinationOperation.AdmitInitialSource)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var sourceJob = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(predecessor.JobId) &&
            j.ProjectId == project, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        if (predecessor.State != CoordinationIntentState.Succeeded || sourceJob.State != JobState.Succeeded ||
            sourceJob.Attempt != 1 || !Sha256Hex.IsValid(predecessor.ResultSha256))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var sourceContext = new JobContext(sourceJob.Id, sourceJob.Kind, sourceJob.ProjectId, sourceJob.Attempt,
            sourceJob.PayloadJson, sourceJob.BindingSha256);
        await EfCoordinationSourceExecutionStore.RequireTerminalReceiptAsync(context, sourceContext, pins,
            predecessor.ResultSha256!, now, cancellation);
        var payload = sourceContext.Payload<EngineeringRunJob>();
        var source = await CaptureAsync(context, project, payload.RunId, cancellation);
        if (source.State.Run.Status != EngineeringRunStatus.Generated ||
            source.State.Run.Phase != "SourceOnlyGenerated" || source.State.Run.JobId != sourceJob.Id)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var pin = approved.Models.Single(m => m.Role == AgentRole.LeadSoftwareEngineer);
        var origin = new CoordinatedReviewOrigin(grant.Id, revision, grantSha256, predecessor.Id,
            predecessor.JobId, predecessor.ResultSha256!);
        return (grant, predecessor, Binding(source, pin.Name, pin.Digest) with { CoordinationOrigin = origin }, history);
    }

    private static async Task<Job> RequireLeadReservationAsync(AppDbContext context, CoordinationGrant grant,
        CoordinationIntent predecessor, LeadReviewBinding expected, CoordinationIntent intent,
        CancellationToken cancellation, AgentRole role = AgentRole.LeadSoftwareEngineer)
    {
        var binding = intent.Binding(grant);
        var job = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(intent.JobId) &&
            j.ProjectId == grant.ProjectId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var review = await FindAsync(context, grant.ProjectId, job.Id, role, cancellation);
        var receipt = ReservationPayload(binding);
        var kind = ReviewEvent(role, "Reserved");
        var rows = await context.ActivityEvents.Where(e => e.ProjectId == grant.ProjectId &&
            e.Kind == kind && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).Take(2).ToListAsync(cancellation);
        if (intent.Operation != ReviewOperation(role) || binding.PredecessorSha256 != predecessor.ResultSha256 ||
            binding.InputSha256 != expected.Digest(role) || binding.Model != expected.Model ||
            binding.ModelDigest != expected.ModelDigest || job.Kind != SourceReviewRoles.JobKind(role) ||
            job.MaxAttempts != 1 || DelegatedReviewEvidence.ReadReviewBinding(job, role) != expected ||
            !review.Matches(expected, role) || review.CreatedUtc != intent.CreatedUtc || job.CreatedUtc != intent.CreatedUtc ||
            rows.Count != 1 || rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].CreatedUtc != intent.CreatedUtc || rows[0].SourceSha256 != expected.SourceSha256 ||
            rows[0].Model != expected.Model || rows[0].PayloadJson != receipt)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return job;
    }

    private static string ReservationPayload(CoordinationIntentBinding binding) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        intentSha256 = binding.Digest(),
        binding.JobId,
        binding.GrantSha256,
        binding.PredecessorSha256,
        binding.InputSha256,
    });
}
