using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Coordination;

/// <summary>Read-only source authority derived from the exact persisted reservation.</summary>
public sealed record CoordinationSourceAuthority(
    string GrantId, string GrantSha256, string IntentId, string JobId, string RunId,
    string AdmissionSha256, string Model, string ModelDigest);

/// <summary>Infrastructure boundary for transaction-local validation of the durable source reservation.
/// Model pins are supplied by the Host application service, never by an HTTP caller.</summary>
public interface ICoordinationSourceExecutionStore
{
    Task<CoordinationSourceAuthority> RequireAsync(JobContext job, bool queued,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation);

    Task RequireRoundAsync(CoordinationSourceRound round, IReadOnlyList<CoordinationModel> currentModels,
        CancellationToken cancellation);

    Task<CoordinationSourceRound> StartTaskAsync(JobContext job, CoordinationSourceAuthority authority,
        string workItemId, IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation);

    Task RecordInspectionAsync(CoordinationSourceRound round, AtlasInspection inspection,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation);

    Task RecordRejectionAsync(CoordinationSourceRound round, int attempt, string category,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation);

    Task CommitTaskAsync(CoordinationSourceRound round, EngineeringResult result, ObservedAcceptedTransport accepted,
        EngineerProtocolQualification? qualification, IAtlasLedger ledger, IReadOnlyList<CoordinationModel> currentModels,
        CancellationToken cancellation);

    Task<string> FinishAsync(JobContext job, CoordinationSourceAuthority authority,
        IReadOnlyList<CoordinationModel> currentModels, CancellationToken cancellation);

    Task RequireCommittedAsync(JobContext job, string resultSha256, IReadOnlyList<CoordinationModel> currentModels,
        CancellationToken cancellation);
}

/// <summary>Resolves the actual configured local role roster on every authority read.
/// Delegates only exact source-task mutations to the original engineering persistence transaction;
/// does not reserve, schedule, invoke a provider or approve a grant.</summary>
public sealed class CoordinationSourceAuthorityService(
    ICoordinationSourceExecutionStore store, RoleModelService roleModels, IModelCatalog catalog)
{
    public async Task<CoordinationModel[]> ResolvePinsAsync(ProjectId project, CancellationToken cancellation)
    {
        var pins = new List<CoordinationModel>();
        foreach (var role in CoordinationOperations.ModelRoles(CoordinationPhase.SourceAndReview))
        {
            var model = await roleModels.InstalledAsync(project, role, cancellation);
            var digest = await catalog.DigestAsync(model, cancellation);
            if (!Sha256Hex.IsValid(digest))
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            pins.Add(new(role, model, digest!));
        }

        return [.. pins];
    }

    public async Task<CoordinationSourceAuthority> RequireAsync(JobContext job, bool queued,
        CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var pins = await ResolvePinsAsync(project, cancellation);
        return await store.RequireAsync(job, queued, pins, cancellation);
    }

    public async Task RequireRoundAsync(CoordinationSourceRound round, CancellationToken cancellation)
    {
        var project = round.Job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var pins = await ResolvePinsAsync(project, cancellation);
        await store.RequireRoundAsync(round, pins, cancellation);
    }

    public async Task<CoordinationSourceRound> StartTaskAsync(JobContext job, CoordinationSourceAuthority authority,
        string workItemId, CancellationToken cancellation) =>
        await store.StartTaskAsync(job, authority, workItemId,
            await ResolveJobPinsAsync(job, cancellation), cancellation);

    public async Task RecordInspectionAsync(CoordinationSourceRound round, AtlasInspection inspection,
        CancellationToken cancellation) =>
        await store.RecordInspectionAsync(round, inspection, await ResolveJobPinsAsync(round.Job, cancellation), cancellation);

    public async Task RecordRejectionAsync(CoordinationSourceRound round, int attempt, string category,
        CancellationToken cancellation) =>
        await store.RecordRejectionAsync(round, attempt, category,
            await ResolveJobPinsAsync(round.Job, cancellation), cancellation);

    public async Task CommitTaskAsync(CoordinationSourceInvocation invocation, EngineeringResult result,
        EngineerProtocolQualification? qualification, IAtlasLedger ledger, CancellationToken cancellation) =>
        await store.CommitTaskAsync(invocation.Round, result, invocation.RequireAccepted(), qualification, ledger,
            await ResolveJobPinsAsync(invocation.Round.Job, cancellation), cancellation);

    public async Task<string> FinishAsync(JobContext job, CoordinationSourceAuthority authority,
        CancellationToken cancellation) =>
        await store.FinishAsync(job, authority, await ResolveJobPinsAsync(job, cancellation), cancellation);

    public async Task RequireCommittedAsync(JobContext job, string resultSha256, CancellationToken cancellation) =>
        await store.RequireCommittedAsync(job, resultSha256, await ResolveJobPinsAsync(job, cancellation), cancellation);

    private Task<CoordinationModel[]> ResolveJobPinsAsync(JobContext job, CancellationToken cancellation) =>
        ResolvePinsAsync(job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized), cancellation);
}
