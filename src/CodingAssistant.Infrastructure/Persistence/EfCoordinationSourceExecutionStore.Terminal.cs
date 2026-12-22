using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed record CoordinationSourceTerminalReceipt(int SchemaVersion, string GrantSha256, string IntentSha256,
    string JobId, string RunId, string PlanSha256, string SourceSha256, int TaskCount, string TaskReceiptsSha256);

internal sealed partial class EfCoordinationSourceExecutionStore
{
    public async Task<string> FinishAsync(JobContext job, CoordinationSourceAuthority authority,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var now = Clock.GetUtcNow();
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, job, false,
            currentModels, now, cancellation);
        if (authority != ReadAuthority(job, work.State, work.Grant, work.Intent) ||
            await context.InferenceLeases.AnyAsync(l => l.ProjectId == work.Grant.ProjectId &&
                l.State == InferenceLeaseState.Active, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var receipt = await BuildTerminalReceiptAsync(context, job, work.State, work.Grant, work.Intent, cancellation);
        var result = CanonicalJson.Hash(receipt).Value;
        work.State.Finish(true, null, now);
        work.Intent.Succeed(work.Grant, job.Id.Value, job.Attempt, result, now);
        ActivityLog.Append(context, ActivityEvent.Create(work.Grant.ProjectId, "CoordinationSourceCompleted", now,
            new ActivityDetails(ReferenceType: "CoordinationIntent", ReferenceId: work.Intent.Id,
                SourceSha256: receipt.SourceSha256, Model: authority.Model,
                PayloadJson: JsonSerializer.Serialize(receipt))));
        await EfEngineeringStore.SaveWithLedgerAsync(context, work.State, null, ErrorCode.InvalidState, cancellation);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    public async Task RequireCommittedAsync(JobContext job, string resultSha256,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation)
    {
        await using var context = await Contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        await RequireTerminalReceiptAsync(context, job, currentModels, resultSha256, Clock.GetUtcNow(), cancellation);
    }

    internal static async Task RequireTerminalReceiptAsync(AppDbContext context, JobContext job,
        IReadOnlyList<CoordinationModel> currentModels, string resultSha256, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var work = await EfEngineeringStore.RequireCoordinatedSourceAsync(context, job, false,
            currentModels, now, cancellation, completed: true);
        await RequireRetainedSourceReceiptAsync(context, job, work.State, work.Grant, work.Intent,
            resultSha256, cancellation);
    }

    // Readback only, for an already validated source identity. This does not
    // establish current grant authority or permit a successor.
    internal static async Task RequireRetainedSourceReceiptAsync(AppDbContext context, JobContext job,
        EngineeringRunState state, CoordinationGrant grant, CoordinationIntent intent, string resultSha256,
        CancellationToken cancellation)
    {
        var receipt = await BuildTerminalReceiptAsync(context, job, state, grant, intent, cancellation);
        var digest = CanonicalJson.Hash(receipt).Value;
        var payload = JsonSerializer.Serialize(receipt);
        var rows = await context.ActivityEvents.Where(e => e.ProjectId == grant.ProjectId &&
            e.Kind == "CoordinationSourceCompleted" && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).Take(2).ToListAsync(cancellation);
        if (intent.State != CoordinationIntentState.Succeeded || rows.Count != 1 || digest != resultSha256 ||
            intent.ResultSha256 != digest || state.Run.Phase != "SourceOnlyGenerated" ||
            state.Run.UpdatedUtc != intent.FinishedUtc ||
            rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].CreatedUtc != intent.FinishedUtc || rows[0].SourceSha256 != receipt.SourceSha256 ||
            rows[0].Model != state.Run.Model || rows[0].PayloadJson != payload)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    private static async Task<CoordinationSourceTerminalReceipt> BuildTerminalReceiptAsync(AppDbContext context,
        JobContext job, EngineeringRunState state, CoordinationGrant grant, CoordinationIntent intent,
        CancellationToken cancellation)
    {
        var plan = state.Planning.RequireCurrentApprovedPlan();
        var authority = ReadAuthority(job, state, grant, intent);
        var tasks = state.Tasks.OrderBy(t => t.Ordinal).ToArray();
        if (tasks.Length == 0 || tasks.Length != plan.Outline.Tasks.Count || state.Sources.Count == 0 ||
            !tasks.Select(t => t.WorkItemId).SequenceEqual(plan.Outline.Tasks.Select(t => t.Id)) ||
            tasks.Any(t => t.Status != EngineeringTaskStatus.Completed || t.StartedUtc is null || t.CompletedUtc is null) ||
            state.Sources.Any(f => Sha256Hex.Of(f.Content).Value != f.Sha256) || state.Run.Strategy != "Primary" ||
            await context.EngineeringSourceInheritance.AnyAsync(i => i.RunId == state.Run.Id, cancellation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        state.Planning.Architecture.ValidatePlannedFiles([.. state.Sources.Select(f => f.Path)]);
        var rows = await context.ActivityEvents.Where(e => e.ProjectId == grant.ProjectId &&
            e.Kind == "CoordinationSourceTaskCommitted" && e.ReferenceType == "CoordinationIntent" &&
            e.ReferenceId == intent.Id).OrderBy(e => e.ReferenceSequence).ToListAsync(cancellation);
        var writes = await context.EngineeringSourceWrites.Where(w => w.RunId == state.Run.Id)
            .OrderBy(w => w.Sequence).ToListAsync(cancellation);
        var provenance = await context.EngineeringSourceProvenance.Where(p => p.RunId == state.Run.Id).ToListAsync(cancellation);
        if (rows.Count != tasks.Length || writes.Count != tasks.Length || provenance.Count != tasks.Length)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var previous = Sha256Hex.Of("").Value;
        var receipts = new List<CoordinationSourceTaskReceipt>();
        var usedLeases = new HashSet<string>(StringComparer.Ordinal);
        for (var ordinal = 0; ordinal < tasks.Length; ordinal++)
        {
            var task = tasks[ordinal];
            var row = rows[ordinal];
            var write = writes[ordinal];
            CoordinationSourceTaskReceipt receipt;
            try
            {
                receipt = JsonSerializer.Deserialize<CoordinationSourceTaskReceipt>(row.PayloadJson)
                    ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }
            catch (JsonException)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if (task.Ordinal != ordinal || row.ReferenceSequence != ordinal || row.CreatedUtc != task.CompletedUtc ||
                row.Actor != ActivityActor.Host || row.Origin != ActivityOrigin.HostObservation ||
                row.Model != authority.Model || row.SourceSha256 != receipt.AfterSourceSha256 ||
                receipt.SchemaVersion != 1 || receipt.GrantSha256 != grant.BindingSha256 ||
                receipt.IntentSha256 != intent.BindingSha256 || receipt.JobId != job.Id.Value ||
                receipt.RunId != state.Run.Id || receipt.WorkItemId != task.WorkItemId || receipt.Ordinal != ordinal ||
                receipt.ModelDigest != authority.ModelDigest || receipt.BeforeSourceSha256 != previous ||
                !Sha256Hex.IsValid(receipt.AfterSourceSha256) || !Sha256Hex.IsValid(receipt.ResponseSha256) ||
                !Sha256Hex.IsValid(receipt.ChangesSha256) || !Sha256Hex.IsValid(receipt.ProviderCompletionSha256) ||
                !HexId.IsValid(receipt.LeaseId) || !usedLeases.Add(receipt.LeaseId) ||
                write.LeaseId != receipt.LeaseId || write.BeforeSourceSha256 != previous ||
                write.AfterSourceSha256 != receipt.AfterSourceSha256)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var saved = provenance.SingleOrDefault(p => p.LeaseId == receipt.LeaseId);
            if (saved is null || saved.WorkItemId != task.WorkItemId || saved.PlanSha256 != plan.PlanSha256 ||
                saved.BeforeSourceSha256 != previous || saved.AfterSourceSha256 != receipt.AfterSourceSha256 ||
                saved.ChangesSha256 != receipt.ChangesSha256 || saved.CreatedUtc != task.CompletedUtc)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            var round = new CoordinationSourceRound(job, authority, task.WorkItemId, previous);
            var lease = await EfInferenceLeaseStore.AcceptedEngineeringLeaseAsync(context, grant.ProjectId,
                receipt.LeaseId, cancellation);
            if (lease is null || lease.ReferenceId != round.ReferenceId || lease.SourceSha256 != previous ||
                lease.Model != authority.Model || lease.ModelDigest != receipt.ModelDigest ||
                lease.ResponseSha256 != receipt.ResponseSha256)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await RequireProviderActivityAsync(context, round, receipt.LeaseId, "OllamaRequestStarted",
                round.AdmissionPayload(), cancellation);
            var completions = await context.ActivityEvents.Where(e => e.ProjectId == grant.ProjectId &&
                e.Kind == "OllamaResponseAccepted" && e.ReferenceType == "OllamaRequest" &&
                e.ReferenceId == receipt.LeaseId && e.Actor == ActivityActor.SoftwareEngineer &&
                e.Origin == ActivityOrigin.HostObservation && e.SourceSha256 == previous &&
                e.Model == authority.Model).Take(2).ToListAsync(cancellation);
            if (completions.Count != 1 || Sha256Hex.Of(completions[0].PayloadJson).Value != receipt.ProviderCompletionSha256)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            previous = receipt.AfterSourceSha256;
            receipts.Add(receipt);
        }

        if (previous != state.SourceFingerprint())
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return new(1, grant.BindingSha256, intent.BindingSha256, job.Id.Value, state.Run.Id, plan.PlanSha256,
            previous, tasks.Length, CanonicalJson.Hash(receipts).Value);
    }
}
