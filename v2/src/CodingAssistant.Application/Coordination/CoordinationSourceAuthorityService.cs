using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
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
}

/// <summary>Resolves the actual configured local role roster on every authority read.
/// Does not reserve, schedule, invoke a provider, write source or approve a grant.</summary>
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
}
