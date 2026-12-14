using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Shared source provider lease fence. Ordinary lease admission cannot be used
/// to bypass a reserved source job. Coordinated admission and accepted completion both
/// verify current durable authority inside the original inference transaction.</summary>
internal static class EfCoordinationSourceLeaseFence
{
    public static async Task RequireOrdinaryAsync(AppDbContext context, InferenceLease lease, CancellationToken cancellation)
    {
        var parts = lease.ReferenceId.Split(':');
        if (parts.Length == 3 && parts[0] == "engineering" && HexId.IsValid(parts[1]))
        {
            var attached = await context.EngineeringRuns.Where(r => r.ProjectId == lease.ProjectId && r.Id == parts[1])
                .Select(r => r.JobId).SingleOrDefaultAsync(cancellation);
            if (attached is { } job && await context.CoordinationIntents.AnyAsync(i =>
                i.ProjectId == lease.ProjectId && i.JobId == job.Value &&
                i.Operation == CoordinationOperation.AdmitInitialSource, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }
        }

        if (await context.CoordinationIntents.AnyAsync(i => i.ProjectId == lease.ProjectId &&
            i.Operation == CoordinationOperation.AdmitInitialSource && i.State == CoordinationIntentState.Reserved, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }
    }

    public static async Task RequireAsync(AppDbContext context, InferenceLease lease, ActivityEvent activity,
        CoordinationSourceRound round, IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation)
    {
        var now = lease.State == InferenceLeaseState.Active ? lease.StartedUtc :
            lease.FinishedUtc ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, round.Job, false, pins, now, cancellation);
        var intent = work.Intent.Binding(work.Grant);
        var expected = new CoordinationSourceAuthority(work.Grant.Id, work.Grant.BindingSha256, work.Intent.Id,
            round.Job.Id.Value, work.State.Run.Id,
            intent.SourceAdmissionSha256 ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            intent.Model ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            intent.ModelDigest ?? throw new DomainException(ErrorCode.DelegationNotAuthorized));
        if (round.Authority != expected || lease.ProjectId != work.Grant.ProjectId ||
            lease.Role != AgentRole.SoftwareEngineer || lease.Model != expected.Model ||
            lease.ReferenceId != round.ReferenceId || lease.SourceSha256 != round.SourceSha256 ||
            work.State.SourceFingerprint() != round.SourceSha256 ||
            work.State.NextTask is not { Status: EngineeringTaskStatus.Running } task || task.WorkItemId != round.WorkItemId ||
            activity.ProjectId != lease.ProjectId || activity.ReferenceType != "OllamaRequest" ||
            activity.ReferenceId != lease.Id || activity.Actor != ActivityActor.SoftwareEngineer ||
            activity.Origin != ActivityOrigin.HostObservation || activity.SourceSha256 != lease.SourceSha256 ||
            activity.Model != lease.Model)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (lease.State == InferenceLeaseState.Active)
        {
            if (activity.Kind != "OllamaRequestStarted" || activity.PayloadJson != round.AdmissionPayload() ||
                await context.InferenceLeases.AnyAsync(l => l.ProjectId == lease.ProjectId &&
                    l.State == InferenceLeaseState.Active, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            return;
        }

        var admissionPayload = round.AdmissionPayload();
        if (lease.State != InferenceLeaseState.ResponseAccepted || lease.ModelDigest != expected.ModelDigest ||
            (activity.Kind == "OllamaResponseAccepted" && !Sha256Hex.IsValid(lease.ResponseSha256) &&
                (lease.ResponseSha256 is not null || activity.PayloadJson != round.NonCandidatePayload())) ||
            (activity.Kind == "OllamaNativeToolResponseAccepted" && lease.ResponseSha256 is not null) ||
            activity.Kind is not ("OllamaResponseAccepted" or "OllamaNativeToolResponseAccepted") ||
            !await context.InferenceLeases.AnyAsync(l => l.Id == lease.Id && l.ProjectId == lease.ProjectId &&
                l.Role == lease.Role && l.Model == lease.Model && l.ReferenceId == lease.ReferenceId &&
                l.SourceSha256 == lease.SourceSha256 && l.State == InferenceLeaseState.Active, cancellation) ||
            !await context.ActivityEvents.AnyAsync(e => e.ProjectId == lease.ProjectId &&
                e.Kind == "OllamaRequestStarted" && e.ReferenceType == "OllamaRequest" && e.ReferenceId == lease.Id &&
                e.Actor == ActivityActor.SoftwareEngineer && e.Origin == ActivityOrigin.HostObservation &&
                e.SourceSha256 == lease.SourceSha256 && e.Model == lease.Model && e.PayloadJson == admissionPayload, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }
}
