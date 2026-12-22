using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Planning;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.CoordinationWorkflows;

/// <summary>Read-only authority checks against the actual durable job and reservation.
/// Artifact commits are owned by the original interview and planning stores.</summary>
public interface ICoordinationPlanningExecutionStore
{
    Task<CoordinationPlanningInput> RequireAsync(JobContext job, bool running, CancellationToken cancellation);

    Task RequireCommittedAsync(JobContext job, string resultSha256, CancellationToken cancellation);
}

/// <summary>One ordinary proposal, one durable attempt. Existing agent contracts retain their
/// bounded protocol correction rounds. No approval or successor dispatch occurs in this handler.</summary>
internal sealed class CoordinationPlanningHandler(
    ICoordinationPlanningExecutionStore store,
    DiscoveryService discovery,
    PlanningService planning,
    RoleModelService roleModels,
    IModelCatalog catalog,
    ICoordinationPlanningWake wake) : IJobHandler
{
    public string Kind => CoordinationPlanningJob.JobKind;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        var input = await store.RequireAsync(job, false, cancellation);
        await RequireModelAsync(job, input, cancellation);
        return null;
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var input = await store.RequireAsync(job, true, cancellation);
        async Task RequireCurrent(CancellationToken token)
        {
            var current = await store.RequireAsync(job, true, token);
            if (current != input)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            await RequireModelAsync(job, input, token);
        }

        var invocation = new CoordinationPlanningInvocation(job, input, RequireCurrent);
        await RequireCurrent(cancellation);
        var hash = input.Operation switch
        {
            CoordinationOperation.DraftSpecification =>
                (await discovery.DraftCoordinatedAsync(project, invocation, cancellation)).LatestSpecification?.Sha256
                    ?? throw new DomainException(ErrorCode.InvalidState),
            CoordinationOperation.RecommendTechnologyStack or CoordinationOperation.RecommendArchitectureStyle =>
                (await planning.RecommendCoordinatedAsync(project, invocation, cancellation)).ProposalSha256,
            CoordinationOperation.DraftPlan =>
                (await planning.GeneratePlanCoordinatedAsync(project, invocation, cancellation)).PlanSha256,
            _ => throw new DomainException(ErrorCode.DelegationNotAuthorized),
        };
        await store.RequireCommittedAsync(job, hash, cancellation);
        return JobOutcome.Success;
    }

    public bool MayResume(JobContext job) => false; // One approved attempt.

    public bool HasNextStep(JobContext job) => job.ProjectId is not null;

    public Task AfterSucceededAsync(JobContext job, CancellationToken cancellation) =>
        job.ProjectId is { } project
            ? wake.AfterCommitAsync(project) : Task.CompletedTask;

    private async Task RequireModelAsync(JobContext job, CoordinationPlanningInput input, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        var model = await roleModels.InstalledAsync(project, CoordinationOperations.Role(input.Operation), cancellation);
        if (model != input.Model || await catalog.DigestAsync(model, cancellation) != input.ModelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
    }
}
