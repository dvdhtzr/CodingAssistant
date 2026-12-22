using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed record CoordinationSourceTaskReceipt(int SchemaVersion, string GrantSha256, string IntentSha256,
    string JobId, string RunId, string WorkItemId, int Ordinal, string LeaseId, string ModelDigest,
    string BeforeSourceSha256, string AfterSourceSha256, string ResponseSha256, string ChangesSha256,
    string ProviderCompletionSha256);

internal sealed partial class EfCoordinationSourceExecutionStore
{
    public async Task<CoordinationSourceRound> StartTaskAsync(JobContext job, CoordinationSourceAuthority authority,
        string workItemId, IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var now = Clock.GetUtcNow();
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, job, false,
            currentModels, now, cancellation);
        if (authority != ReadAuthority(job, work.State, work.Grant, work.Intent) ||
            work.State.NextTask is not { Status: EngineeringTaskStatus.Pending } next || next.WorkItemId != workItemId)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var source = work.State.SourceFingerprint();
        work.State.StartTask(workItemId, now);
        await EfEngineeringStore.SaveWithLedgerAsync(context, work.State, null, ErrorCode.InvalidState, cancellation);
        await transaction.CommitAsync(cancellation);
        return new(job, authority, workItemId, source);
    }

    public Task RecordInspectionAsync(CoordinationSourceRound round, AtlasInspection inspection,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation) =>
        RecordAsync(round, currentModels, (state, now) => state.RecordAtlasInspection(round.WorkItemId, inspection.Name,
            inspection.SourceRevision, inspection.ResultCount, now), cancellation);

    public Task RecordRejectionAsync(CoordinationSourceRound round, int attempt, string category,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation) =>
        RecordAsync(round, currentModels, (state, now) =>
            state.RecordOutputRejection(round.WorkItemId, attempt, category, now), cancellation);

    private async Task RecordAsync(CoordinationSourceRound round, IReadOnlyList<CoordinationModel> currentModels,
        Action<EngineeringRunState, DateTimeOffset> change, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var now = Clock.GetUtcNow();
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, round.Job, false,
            currentModels, now, cancellation);
        RequireRoundBinding(round, work.State, work.Grant, work.Intent);
        change(work.State, now);
        await EfEngineeringStore.SaveWithLedgerAsync(context, work.State, null, ErrorCode.InvalidState, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    public async Task CommitTaskAsync(CoordinationSourceRound round, EngineeringResult result,
        ObservedAcceptedTransport accepted, EngineerProtocolQualification? qualification, IAtlasLedger ledger,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var now = Clock.GetUtcNow();
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, round.Job, false,
            currentModels, now, cancellation);
        var state = work.State;
        RequireRoundBinding(round, state, work.Grant, work.Intent);
        if (!HexId.IsValid(accepted.LeaseId) || accepted.ModelDigest != round.Authority.ModelDigest ||
            accepted.ResponseSha256 != result.ResponseSha256 || !Sha256Hex.IsValid(accepted.ResponseSha256))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var changesSha256 = CanonicalJson.Hash(ChangeSetRules.Validate(result.Changes)).Value;
        var completionPayload = "{}";
        if (qualification is not null)
        {
            var proof = result.QualifiedCandidate ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            proof.Validate();
            var scope = proof.Scope;
            if (scope.ProjectId != work.Grant.ProjectId || scope.RunId != state.Run.Id ||
                scope.JobId != round.Job.Id || scope.WorkItemId != round.WorkItemId ||
                scope.ModelDigest != round.Authority.ModelDigest || scope.Qualification != qualification ||
                proof.LeaseId != accepted.LeaseId || proof.ResponseSha256 != result.ResponseSha256 ||
                proof.ChangesSha256 != changesSha256)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            state.RequireQualifiedCandidate(proof);
            if (!await EfInferenceLeaseStore.AcceptedQualifiedCandidateAsync(context, proof, cancellation))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            completionPayload = proof.CompletionPayload();
        }
        else if (result.QualifiedCandidate is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var lease = await EfInferenceLeaseStore.AcceptedEngineeringLeaseAsync(context, work.Grant.ProjectId,
            accepted.LeaseId, cancellation);
        if (lease is null || lease.ReferenceId != round.ReferenceId || lease.SourceSha256 != round.SourceSha256 ||
            lease.Model != round.Authority.Model || lease.ModelDigest != accepted.ModelDigest ||
            lease.ResponseSha256 != accepted.ResponseSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await RequireProviderActivityAsync(context, round, accepted.LeaseId, "OllamaRequestStarted",
            round.AdmissionPayload(), cancellation);
        await RequireProviderActivityAsync(context, round, accepted.LeaseId, "OllamaResponseAccepted",
            completionPayload, cancellation);

        var task = state.NextTask!;
        var sequence = (await context.AtlasLedger.Where(e => e.RunId == state.Run.Id)
            .MaxAsync(e => (int?)e.Sequence, cancellation) ?? 0) + 1;
        var (before, after) = state.CompleteTask(round.WorkItemId, result.Changes, now, result.ResponseSha256, accepted.LeaseId);
        var afterSha256 = state.SourceFingerprint();
        var provenance = state.Added.OfType<EngineeringSourceProvenance>().SingleOrDefault();
        if (provenance is null || provenance.LeaseId != accepted.LeaseId || provenance.ChangesSha256 != changesSha256 ||
            provenance.BeforeSourceSha256 != round.SourceSha256 || provenance.AfterSourceSha256 != afterSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var receipt = new CoordinationSourceTaskReceipt(1, work.Grant.BindingSha256, work.Intent.BindingSha256,
            round.Job.Id.Value, state.Run.Id, round.WorkItemId, task.Ordinal, accepted.LeaseId, accepted.ModelDigest,
            round.SourceSha256, afterSha256, accepted.ResponseSha256, changesSha256, Sha256Hex.Of(completionPayload).Value);
        ActivityLog.Append(context, ActivityEvent.Create(work.Grant.ProjectId, "CoordinationSourceTaskCommitted", now,
            new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: work.Intent.Id,
                ReferenceSequence: task.Ordinal, SourceSha256: afterSha256, Model: round.Authority.Model,
                PayloadJson: JsonSerializer.Serialize(receipt))));
        await EfEngineeringStore.SaveWithLedgerAsync(context, state,
            ledger.Next(state.Run.Id, sequence, round.WorkItemId, before, after, now), ErrorCode.InvalidState, cancellation);
        await transaction.CommitAsync(cancellation);
    }

    private static async Task RequireProviderActivityAsync(AppDbContext context, CoordinationSourceRound round,
        string leaseId, string kind, string payload, CancellationToken cancellation)
    {
        var count = await context.ActivityEvents.CountAsync(e => e.ProjectId == round.Job.ProjectId &&
            e.Kind == kind && e.ReferenceType == "OllamaRequest" && e.ReferenceId == leaseId &&
            e.Actor == ActivityActor.SoftwareEngineer && e.Origin == ActivityOrigin.HostObservation &&
            e.SourceSha256 == round.SourceSha256 && e.Model == round.Authority.Model && e.PayloadJson == payload, cancellation);
        if (count != 1)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }
}
