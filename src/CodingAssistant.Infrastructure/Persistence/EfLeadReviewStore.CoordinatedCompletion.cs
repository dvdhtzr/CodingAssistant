using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed record CoordinatedLeadTerminalReceipt(int SchemaVersion, string GrantSha256, string IntentSha256,
    string SourceResultSha256, string JobId, string ReviewBindingSha256, string RunId, string SourceSha256,
    string LineageSha256, string ModelDigest, string ReportsSha256, int FileCount, string FileReceiptsSha256);

internal sealed partial class EfLeadReviewStore
{
    public Task<LeadReviewWork> RequireWorkAsync(JobContext job, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation) => TransactionAsync(async context =>
    {
        var work = await RequireLeadCurrentAsync(context, job, false, pins, now, cancellation);
        var project = await EfProjectStore.FindAsync(context, work.Grant.ProjectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        return new LeadReviewWork(work.Review, work.Source.State, project.Objective);
    }, cancellation);

    // Independently parse the exact accepted response against the authoritative
    // current source. Store only hashes, never raw model output.
    public Task<CoordinationLeadFileEvidence> RecordValidatedAsync(CoordinationLeadRound round, AcceptedAgentReply receipt,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation) =>
        TransactionAsync(async context =>
        {
            var work = await RequireLeadCurrentAsync(context, round.Job, false, pins, now, cancellation);
            var file = work.Source.State.Sources.SingleOrDefault(f => f.Path == round.Path && f.Sha256 == round.FileSha256)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            if (round.Binding != work.Binding || receipt.ModelDigest != work.Binding.ModelDigest ||
                !Sha256Hex.IsValid(receipt.ResponseSha256) || Sha256Hex.Of(receipt.Text).Value != receipt.ResponseSha256)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await EfInferenceLeaseStore.RequireLeadAcceptedAsync(context, round, receipt.LeaseId,
                receipt.ResponseSha256, cancellation);
            var assessmentSha256 = round.Role == AgentRole.QaEngineer
                ? CanonicalJson.Hash(QaReviewContract.Parse(receipt.Text,
                    work.Source.State.Planning.RequireCurrentApprovedPlan(), file,
                    QaReviewContract.Companions(work.Source.State.Planning.Architecture, file, work.Source.State.Sources))).Value
                : CanonicalJson.Hash(LeadReviewContract.Parse(receipt.Text, file)).Value;
            var evidence = new CoordinationLeadFileEvidence(round, receipt.LeaseId, receipt.ResponseSha256, assessmentSha256);
            if (await context.ActivityEvents.AnyAsync(e => e.ProjectId == work.Grant.ProjectId &&
                e.Kind == "CoordinationReviewCandidateValidated" && e.ReferenceType == "CoordinationReviewFile" &&
                e.ReferenceId == round.ReferenceId, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            ActivityLog.Append(context, ActivityEvent.Create(work.Grant.ProjectId, "CoordinationReviewCandidateValidated", now,
                new ActivityDetails(ReferenceType: "CoordinationReviewFile", ReferenceId: round.ReferenceId,
                    SourceSha256: work.Binding.SourceSha256, Model: work.Binding.Model,
                    PayloadJson: ValidatedPayload(evidence))));
            await context.SaveChangesAsync(cancellation);
            return evidence;
        }, cancellation);

    private static string ValidatedPayload(CoordinationLeadFileEvidence evidence) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        admissionSha256 = Sha256Hex.Of(evidence.Round.AdmissionPayload()).Value,
        evidence.LeaseId,
        evidence.ResponseSha256,
        evidence.AssessmentSha256,
    });

    private static async Task RequireValidatedAsync(AppDbContext context, CoordinationLeadFileEvidence evidence,
        CancellationToken cancellation)
    {
        var round = evidence.Round;
        var project = round.Job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var rows = await context.ActivityEvents.Where(e => e.ProjectId == project &&
            e.Kind == "CoordinationReviewCandidateValidated" && e.ReferenceType == "CoordinationReviewFile" &&
            e.ReferenceId == round.ReferenceId).Take(2).ToListAsync(cancellation);
        if (rows.Count != 1 || rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].SourceSha256 != round.Binding.SourceSha256 || rows[0].Model != round.Binding.Model ||
            rows[0].PayloadJson != ValidatedPayload(evidence))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public Task<string> CompleteAsync(JobContext job, IReadOnlyList<CoordinatedLeadCandidate> candidates,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation) =>
        CompleteCoordinatedAsync(job, candidates.Select(c => new CandidateAssessment<LeadReviewFile>(
            c.Evidence, c.Result.ResponseSha256, CanonicalJson.Hash(c.Result.Assessment).Value,
            new LeadReviewFile(c.Evidence.Round.Path, c.Evidence.Round.FileSha256, c.Evidence.LeaseId,
                c.Result.ResponseSha256, c.Result.Assessment))).ToArray(), AgentRole.LeadSoftwareEngineer,
            (review, reports, source) => review.Complete(reports, source.Sources, now), pins, now, cancellation);

    public Task<string> CompleteQaAsync(JobContext job, IReadOnlyList<CoordinatedQaCandidate> candidates,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation) =>
        CompleteCoordinatedAsync(job, candidates.Select(c => new CandidateAssessment<QaReviewFile>(
            c.Evidence, c.Result.ResponseSha256, CanonicalJson.Hash(c.Result.Assessment).Value,
            new QaReviewFile(c.Evidence.Round.Path, c.Evidence.Round.FileSha256, c.Evidence.LeaseId,
                c.Result.ResponseSha256, c.Result.Assessment))).ToArray(), AgentRole.QaEngineer,
            (review, reports, source) => review.CompleteQa(reports, source, now), pins, now, cancellation);

    private sealed record CandidateAssessment<T>(CoordinationLeadFileEvidence Evidence,
        string ResponseSha256, string AssessmentSha256, T Report) where T : ISourceReviewFile;

    private Task<string> CompleteCoordinatedAsync<T>(JobContext job, IReadOnlyList<CandidateAssessment<T>> candidates,
        AgentRole role, Action<LeadReviewRun, IReadOnlyList<T>, Domain.Engineering.EngineeringRunState> complete,
        IReadOnlyList<CoordinationModel> pins, DateTimeOffset now, CancellationToken cancellation) where T : ISourceReviewFile =>
        TransactionAsync(async context =>
        {
            var work = await RequireLeadCurrentAsync(context, job, false, pins, now, cancellation);
            if (job.Kind != SourceReviewRoles.JobKind(role) ||
                candidates.Count != work.Source.State.Sources.Count ||
                await context.InferenceLeases.AnyAsync(l => l.ProjectId == work.Grant.ProjectId &&
                    l.State == InferenceLeaseState.Active, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var reports = new List<T>();
            foreach (var candidate in candidates.OrderBy(c => c.Evidence.Round.Path, StringComparer.Ordinal))
            {
                var evidence = candidate.Evidence;
                var round = evidence.Round;
                if (round.Job != job || round.Role != role || round.Binding != work.Binding ||
                    evidence.ResponseSha256 != candidate.ResponseSha256 ||
                    evidence.AssessmentSha256 != candidate.AssessmentSha256)
                {
                    throw new DomainException(ErrorCode.DelegationNotAuthorized);
                }

                await EfInferenceLeaseStore.RequireLeadAcceptedAsync(context, round, evidence.LeaseId,
                    evidence.ResponseSha256, cancellation);
                await RequireValidatedAsync(context, evidence, cancellation);
                reports.Add(candidate.Report);
            }

            complete(work.Review, reports, work.Source.State);
            var receipt = await BuildLeadReceiptAsync(context, job, work.Grant, work.Intent, work.Binding,
                work.Review, work.Source, cancellation);
            var result = CanonicalJson.Hash(receipt).Value;
            work.Intent.Succeed(work.Grant, job.Id.Value, job.Attempt, result, now);
            var prefix = SourceReviewRoles.Prefix(role);
            foreach (var report in reports)
            {
                ActivityLog.Append(context, ActivityEvent.Create(work.Grant.ProjectId, prefix + "FileReviewed", now,
                    new ActivityDetails(ActivityActors.From(role), ReferenceType: prefix + "Review",
                        ReferenceId: job.Id.Value, SourceSha256: work.Binding.SourceSha256, Model: work.Binding.Model,
                        PayloadJson: JsonSerializer.Serialize(new
                        {
                            leaseId = report.LeaseId,
                            work.Review.ModelDigest,
                            report.ResponseSha256,
                            fileSha256 = report.SourceSha256,
                            work.Review.ReportsSha256,
                        }))));
            }

            Activity(context, work.Review, role, "ReviewCompleted", now);
            ActivityLog.Append(context, ActivityEvent.Create(work.Grant.ProjectId, ReviewEvent(role, "Completed"), now,
                new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: work.Intent.Id,
                    SourceSha256: work.Binding.SourceSha256, Model: work.Binding.Model,
                    PayloadJson: JsonSerializer.Serialize(receipt))));
            await context.SaveChangesAsync(cancellation);
            return result;
        }, cancellation);

    public async Task RequireCommittedAsync(JobContext job, string resultSha256, IReadOnlyList<CoordinationModel> pins,
        DateTimeOffset now, CancellationToken cancellation)
    {
        await TransactionAsync(async context =>
        {
            await RequireLeadTerminalReceiptAsync(context, job, pins, resultSha256, now, cancellation);
            return true;
        }, cancellation);
    }

    internal static async Task RequireLeadTerminalReceiptAsync(AppDbContext context, JobContext job,
        IReadOnlyList<CoordinationModel> pins, string resultSha256, DateTimeOffset now, CancellationToken cancellation)
    {
        var work = await RequireLeadCurrentAsync(context, job, false, pins, now, cancellation, completed: true);
        await RequireLeadReceiptAsync(context, job, work.Grant, work.Intent, work.Binding, work.Review,
            work.Source, resultSha256, cancellation);
    }

    // Read-only retained evidence, not permission for another operation. Unlike the
    // active successor boundary, expiry does not erase a historically valid review.
    private static async Task RequireRetainedLeadReceiptAsync(AppDbContext context, Job job, LeadReviewRun review,
        LeadReviewBinding binding, VerificationSource source, CancellationToken cancellation)
    {
        var origin = binding.CoordinationOrigin ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var grant = await context.CoordinationGrants.SingleOrDefaultAsync(g => g.ProjectId == review.ProjectId &&
            g.Id == origin.GrantId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var approved = grant.Binding();
        var role = SourceReviewRoles.FromJobKind(job.Kind);
        if (!origin.MatchesRole(role))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var operation = ReviewOperation(role);
        var intent = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == review.ProjectId &&
            i.GrantId == grant.Id && i.Operation == operation, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var predecessor = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == review.ProjectId &&
            i.GrantId == grant.Id && i.Operation == CoordinationOperation.AdmitInitialSource, cancellation)
            ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var sourceJob = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(predecessor.JobId) &&
            j.ProjectId == review.ProjectId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var sourceBinding = predecessor.Binding(grant);
        if (approved.Phase != CoordinationPhase.SourceAndReview || grant.Revision != origin.GrantRevision ||
            grant.BindingSha256 != origin.GrantSha256 || predecessor.Id != origin.SourceIntentId ||
            predecessor.JobId != origin.SourceJobId || predecessor.ResultSha256 != origin.SourceResultSha256 ||
            predecessor.State != CoordinationIntentState.Succeeded || sourceJob.State != JobState.Succeeded ||
            sourceJob.Attempt != 1 || sourceJob.Kind != EngineeringService.JobKind ||
            sourceJob.BindingSha256 != sourceBinding.SourceAdmissionSha256 || source.State.Run.JobId != sourceJob.Id ||
            source.State.Run.Status != Domain.Engineering.EngineeringRunStatus.Generated ||
            job.State != JobState.Succeeded || job.Attempt != 1 || intent.State != CoordinationIntentState.Succeeded)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var pin = approved.Models.Single(m => m.Role == role);
        var expected = Binding(source, pin.Name, pin.Digest) with { CoordinationOrigin = origin };
        var reviewPredecessor = predecessor;
        if (role == AgentRole.QaEngineer)
        {
            var lead = await context.CoordinationIntents.SingleOrDefaultAsync(i => i.ProjectId == review.ProjectId &&
                i.GrantId == grant.Id && i.Operation == CoordinationOperation.LeadReview, cancellation)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            var leadJob = await context.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(lead.JobId) &&
                j.ProjectId == review.ProjectId, cancellation) ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            if (lead.Id != origin.LeadIntentId || lead.JobId != origin.LeadJobId ||
                lead.ResultSha256 != origin.LeadResultSha256 || lead.State != CoordinationIntentState.Succeeded ||
                leadJob.Kind != SourceReviewRoles.JobKind(AgentRole.LeadSoftwareEngineer) ||
                leadJob.State != JobState.Succeeded)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var leadReview = await FindAsync(context, review.ProjectId, leadJob.Id, AgentRole.LeadSoftwareEngineer, cancellation);
            var leadBinding = DelegatedReviewEvidence.ReadReviewBinding(leadJob, AgentRole.LeadSoftwareEngineer);
            var expectedLeadOrigin = origin with { LeadIntentId = null, LeadJobId = null, LeadResultSha256 = null };
            if (leadBinding.CoordinationOrigin != expectedLeadOrigin)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await RequireRetainedLeadReceiptAsync(context, leadJob, leadReview, leadBinding, source, cancellation);
            reviewPredecessor = lead;
        }

        var retained = await RequireLeadReservationAsync(context, grant, reviewPredecessor, expected, intent, cancellation, role);
        if (expected != binding || retained.Id != job.Id || retained.PayloadJson != job.PayloadJson ||
            retained.BindingSha256 != job.BindingSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var sourceRequest = new JobContext(sourceJob.Id, sourceJob.Kind, sourceJob.ProjectId, sourceJob.Attempt,
            sourceJob.PayloadJson, sourceJob.BindingSha256);
        var sourcePayload = sourceRequest.Payload<EngineeringRunJob>();
        if (sourcePayload.RunId != source.State.Run.Id || sourcePayload.ProjectId != grant.ProjectId.Value ||
            sourcePayload.CoordinationAdmissionSha256 != sourceBinding.SourceAdmissionSha256 ||
            sourcePayload.BoundedAdmissionSha256 is not null || sourcePayload.KnowledgeGrant is not null ||
            sourcePayload.KnowledgePreviousRunId is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await EfEngineeringStore.RequireSourceConfirmationAsync(context, grant, predecessor, source.State.Run.Id,
            sourceJob.Id, sourceBinding.SourceAdmissionSha256!, cancellation);
        await EfCoordinationSourceExecutionStore.RequireRetainedSourceReceiptAsync(context, sourceRequest,
            source.State, grant, predecessor, origin.SourceResultSha256, cancellation);

        var request = new JobContext(job.Id, job.Kind, job.ProjectId, job.Attempt, job.PayloadJson, job.BindingSha256);
        await RequireLeadReceiptAsync(context, request, grant, intent, binding, review, source,
            intent.ResultSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized), cancellation);
    }

    private static async Task RequireLeadReceiptAsync(AppDbContext context, JobContext job, CoordinationGrant grant,
        CoordinationIntent intent, LeadReviewBinding binding, LeadReviewRun review, VerificationSource source,
        string resultSha256, CancellationToken cancellation)
    {
        var receipt = await BuildLeadReceiptAsync(context, job, grant, intent, binding, review, source, cancellation);
        var digest = CanonicalJson.Hash(receipt).Value;
        var kind = ReviewEvent(SourceReviewRoles.FromJobKind(job.Kind), "Completed");
        var rows = await context.ActivityEvents.Where(e => e.ProjectId == grant.ProjectId &&
            e.Kind == kind && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).Take(2).ToListAsync(cancellation);
        if (intent.State != CoordinationIntentState.Succeeded || intent.ResultSha256 != digest ||
            resultSha256 != digest || review.UpdatedUtc != intent.FinishedUtc || rows.Count != 1 ||
            rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].CreatedUtc != intent.FinishedUtc || rows[0].SourceSha256 != binding.SourceSha256 ||
            rows[0].Model != binding.Model || rows[0].PayloadJson != JsonSerializer.Serialize(receipt))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static async Task<CoordinatedLeadTerminalReceipt> BuildLeadReceiptAsync(AppDbContext context,
        JobContext job, CoordinationGrant grant, CoordinationIntent intent, LeadReviewBinding binding,
        LeadReviewRun review, VerificationSource source, CancellationToken cancellation)
    {
        var origin = binding.CoordinationOrigin ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var role = SourceReviewRoles.FromJobKind(job.Kind);
        if (!origin.MatchesRole(role) || review.State != LeadReviewState.Reviewed || !review.Matches(binding, role) ||
            !Sha256Hex.IsValid(review.ReportsSha256) || source.State.SourceFingerprint() != binding.SourceSha256 ||
            source.LineageSha256 != binding.LineageSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        // Keep Lead's existing hash shape, and use the distinct QA role-bound
        // digest, assessment contract and lease namespace for QA.
        var reports = role == AgentRole.QaEngineer
            ? review.QaReports().Select(r => (File: (ISourceReviewFile)r, AssessmentSha256: CanonicalJson.Hash(r.Assessment).Value))
                .OrderBy(r => r.File.Path, StringComparer.Ordinal).ToArray()
            : review.Reports().Select(r => (File: (ISourceReviewFile)r, AssessmentSha256: CanonicalJson.Hash(r.Assessment).Value))
                .OrderBy(r => r.File.Path, StringComparer.Ordinal).ToArray();
        if (reports.Length != source.State.Sources.Count || reports.Length == 0 ||
            reports.Select(r => r.File.Path).Distinct(StringComparer.Ordinal).Count() != reports.Length ||
            reports.Select(r => r.File.LeaseId).Distinct(StringComparer.Ordinal).Count() != reports.Length)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var evidence = new List<string>();
        foreach (var item in reports)
        {
            var report = item.File;
            var file = source.State.Sources.SingleOrDefault(f => f.Path == report.Path &&
                f.Sha256 == report.SourceSha256 && Sha256Hex.Of(f.Content).Value == f.Sha256)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            var round = new CoordinationLeadRound(job, binding, file.Path, file.Sha256);
            await EfInferenceLeaseStore.RequireLeadAcceptedAsync(context, round, report.LeaseId,
                report.ResponseSha256, cancellation);
            var validated = new CoordinationLeadFileEvidence(round, report.LeaseId,
                report.ResponseSha256, item.AssessmentSha256);
            await RequireValidatedAsync(context, validated, cancellation);
            evidence.Add(CanonicalJson.Hash(new
            {
                admissionSha256 = Sha256Hex.Of(round.AdmissionPayload()).Value,
                report.LeaseId,
                report.ResponseSha256,
                assessmentSha256 = item.AssessmentSha256,
            }).Value);
        }

        return new(1, grant.BindingSha256, intent.BindingSha256, origin.SourceResultSha256, job.Id.Value,
            binding.Digest(role), binding.RunId, binding.SourceSha256, binding.LineageSha256, binding.ModelDigest,
            review.ReportsSha256!, reports.Length, CanonicalJson.Hash(evidence).Value);
    }
}
