using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Engineering;

/// <summary>
/// Executes one engineering run as a durable job: each approved task in plan order is assigned, implemented by
/// the Software Engineer and saved with its atlas ledger entry (v1 <c>EngineeringRunCoordinator.RunAsync</c>).
/// The run is re-read before every step, so an owner stop or a changed approval ends it without saving more.
/// Model calls happen outside any transaction.
/// </summary>
public sealed class EngineeringRunHandler(
    ProjectService projects,
    IEngineeringStore store,
    ISoftwareEngineer engineer,
    IAtlasLedger ledger,
    IActivityNotifier notifier,
    TimeProvider clock,
    IEngineerProtocolAdmission? protocolAdmission = null,
    IQualifiedInitialEngineer? qualifiedEngineer = null,
    IQualifiedEngineerCommit? qualifiedCommit = null,
    IEngineeringKnowledgeStore? knowledgeStore = null,
    KnowledgeJobPreparation? knowledge = null) : IJobHandler
{
    public string Kind => EngineeringService.JobKind;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        var payload = job.Payload<EngineeringRunJob>();
        // Coordinated source is disabled until its mandatory provider and commit
        // authority adapter is installed. Never fall back to ordinary admission.
        if (payload.CoordinationAdmissionSha256 is not null)
        {
            return ErrorCode.DelegationNotAuthorized;
        }

        var state = await store.LoadAsync(ProjectId.Parse(payload.ProjectId), payload.RunId, cancellation);
        if (payload.KnowledgeGrant is not null)
        {
            try
            {
                if (knowledgeStore is null || knowledge is null ||
                    protocolAdmission is not null && await protocolAdmission.SelectAsync(state.Run.Model, cancellation) is not null)
                {
                    throw new DomainException(ErrorCode.AgentCapabilityDenied);
                }

                await knowledgeStore.RequireJobAsync(job, queued: true, clock.GetUtcNow(), cancellation);
                return null;
            }
            catch (DomainException error)
            {
                await StopAsync(state.Run.ProjectId, state.Run.Id, error.Error);
                return error.Error;
            }
        }

        // A knowledge job has a distinct binding; stripping its grant must not select the ordinary path.
        if (payload.KnowledgePreviousRunId is not null || job.BindingSha256 != state.Run.PlanSha256)
        {
            return ErrorCode.ApprovalMismatch;
        }

        if (state.Planning.Specification?.Content.StartsWith(BoundedSourceDiagnostic.SpecificationPrefix, StringComparison.Ordinal) == true &&
            (job.Attempt != 0 || !Sha256Hex.IsValid(payload.BoundedAdmissionSha256)))
        {
            return ErrorCode.InvalidState;
        }

        var contractAware = state.Planning.Specification?.Content.StartsWith(
            BoundedSourceDiagnostic.PreparationSpecificationPrefix, StringComparison.Ordinal) == true ||
            state.Planning.LatestPlan?.Outline.TestStrategy.Contains(BoundedSourceDiagnostic.PreparationMarker, StringComparer.Ordinal) == true;
        if (contractAware && (job.Attempt != 0 || state.Run.Status != EngineeringRunStatus.Running ||
            !await store.AdmitContractAwareJobAsync(ProjectId.Parse(payload.ProjectId), job.Id, payload, cancellation)))
        {
            return ErrorCode.InvalidState;
        }

        return state.Run.Status == EngineeringRunStatus.Running ? null : ErrorCode.InvalidState;
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var payload = job.Payload<EngineeringRunJob>();
        // Admission refusal alone is not a provider boundary. Do not run a marked
        // job through an ordinary or qualified path until the coordination-specific
        // provider, accepted response and transactional source commit guards exist.
        if (payload.CoordinationAdmissionSha256 is not null)
        {
            return JobOutcome.Failure(ErrorCode.DelegationNotAuthorized);
        }

        var projectId = ProjectId.Parse(payload.ProjectId);
        var runId = payload.RunId;
        try
        {
            var objective = (await projects.GetAsync(projectId, cancellation)).Objective;
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                var state = await store.LoadAsync(projectId, runId, cancellation);
                if (state.Run.Status != EngineeringRunStatus.Running)
                {
                    return JobOutcome.Success; // Stopped by the owner meanwhile.
                }

                if (state.NextTask is not { } next)
                {
                    await ChangeAsync(projectId, runId, s => s.Finish(success: true, null, clock.GetUtcNow()), cancellation);
                    return JobOutcome.Success;
                }

                await ImplementAsync(projectId, runId, objective, next.WorkItemId, job, payload.KnowledgeGrant, cancellation);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown or owner stop. An owner stop was already recorded, so this is then a no-op.
            await ChangeAsync(projectId, runId, s => s.Interrupt(restart: true, clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
        catch (DomainException error)
        {
            await StopAsync(projectId, runId, error.Error);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            // Failure categories never leak model text, paths or environment details.
            await StopAsync(projectId, runId, ErrorCode.EngineeringFailed);
            throw;
        }
    }

    private async Task ImplementAsync(ProjectId projectId, string runId, string objective, string workItemId,
        JobContext job, KnowledgeJobGrant? grant, CancellationToken cancellation)
    {
        var jobId = job.Id;
        var state = await ChangeAsync(projectId, runId, s => s.StartTask(workItemId, clock.GetUtcNow()), cancellation);
        var plan = state.Planning.LatestPlan!;
        var request = new SoftwareEngineerRequest(projectId, state.Run.Model, objective, state.Planning.Specification!.Content,
            plan, state.Planning.Architecture, plan.Outline.Tasks.Single(t => t.Id == workItemId), state.Sources,
            EngineeringRunState.ReferenceFor(runId, workItemId),
            inspection => ChangeAsync(projectId, runId, s => s.RecordAtlasInspection(workItemId, inspection.Name,
                inspection.SourceRevision, inspection.ResultCount, clock.GetUtcNow()), cancellation),
            (attempt, category) => ChangeAsync(projectId, runId, s => s.RecordOutputRejection(workItemId, attempt, category,
                clock.GetUtcNow()), cancellation))
        {
            WorkBinding = new AgentWorkBinding(runId, workItemId, jobId.Value),
        };
        var mode = protocolAdmission is null ? null : await protocolAdmission.SelectAsync(request.Model, cancellation);
        if (grant is not null)
        {
            if (mode is not null || knowledgeStore is null || knowledge is null)
            {
                throw new DomainException(ErrorCode.AgentCapabilityDenied);
            }

            await ImplementWithKnowledgeAsync(job, state, request, grant, cancellation);
            return;
        }

        if (mode is not null)
        {
            if (qualifiedEngineer is null || qualifiedCommit is null)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var qualified = await qualifiedEngineer.ImplementAsync(request, mode, cancellation);
            var candidate = qualified.QualifiedCandidate ?? throw new DomainException(ErrorCode.InvalidState);
            if (candidate.Scope.ProjectId != projectId || candidate.Scope.RunId != runId ||
                candidate.Scope.JobId != jobId || candidate.Scope.WorkItemId != workItemId ||
                candidate.Scope.Qualification != mode)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            await protocolAdmission!.RequireCurrentAsync(mode, cancellation);
            cancellation.ThrowIfCancellationRequested();
            await qualifiedCommit.CommitAsync(qualified, ledger, clock.GetUtcNow(), cancellation);
            await notifier.NotifyAsync(projectId, CancellationToken.None);
            return;
        }

        var result = await engineer.ImplementAsync(request, cancellation);
        if (result.QualifiedCandidate is not null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        cancellation.ThrowIfCancellationRequested();
        await store.UpdateAsync(projectId, runId, (s, sequence) =>
        {
            var now = clock.GetUtcNow();
            var (before, after) = s.CompleteTask(workItemId, result.Changes, now, result.ResponseSha256);
            return (true, ledger.Next(runId, sequence, workItemId, before, after, now));
        }, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
    }

    private async Task ImplementWithKnowledgeAsync(JobContext job, EngineeringRunState state, SoftwareEngineerRequest request,
        KnowledgeJobGrant grant, CancellationToken cancellation)
    {
        var work = KnowledgeJobWorkIdentity.EngineeringTask(grant, state, job.Id, request.WorkItem.Id);
        var invocation = await knowledge!.RetrieveAsync(request.ProjectId, grant, work, request.ReferenceId,
            state.SourceFingerprint(), RequireCurrentAsync, cancellation);
        var result = await engineer.ImplementAsync(request with { Knowledge = invocation }, cancellation);
        var evidence = invocation.RequireEvidence(result.ResponseSha256);
        await invocation.RequireCurrentAsync(cancellation);
        await knowledgeStore!.CommitAsync(job, request.WorkItem.Id, result, evidence, ledger, clock.GetUtcNow(), cancellation);
        await notifier.NotifyAsync(request.ProjectId, CancellationToken.None);

        async Task RequireCurrentAsync(CancellationToken token)
        {
            if (protocolAdmission is not null && await protocolAdmission.SelectAsync(request.Model, token) is not null)
            {
                throw new DomainException(ErrorCode.AgentCapabilityDenied);
            }

            await knowledgeStore!.RequireTaskAsync(job, request.WorkItem.Id, work, clock.GetUtcNow(), token);
        }
    }

    private async Task StopAsync(ProjectId projectId, string runId, ErrorCode error)
    {
        try
        {
            await ChangeAsync(projectId, runId, s => s.Finish(success: false, error.Code, clock.GetUtcNow()), CancellationToken.None);
        }
        catch (DomainException)
        {
            // The run is gone or already concluded; nothing more to record.
        }
    }

    private async Task<EngineeringRunState> ChangeAsync(ProjectId projectId, string runId, Action<EngineeringRunState> change,
        CancellationToken cancellation)
    {
        var state = await store.UpdateAsync(projectId, runId, (s, _) =>
        {
            change(s);
            return (s, (AtlasLedgerEntry?)null);
        }, cancellation);
        await notifier.NotifyAsync(projectId, CancellationToken.None);
        return state;
    }
}
