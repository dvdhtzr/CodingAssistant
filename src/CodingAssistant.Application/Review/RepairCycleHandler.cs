using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Review;

/// <summary>
/// Runs one admitted repair as a durable job: recaptures exact authority, asks the Software Engineer for scoped
/// replacements outside any transaction, then saves them with their exact accepted inference. A failed, cancelled or
/// interrupted repair is recorded on its child run and is never replayed.
/// </summary>
public sealed class RepairCycleHandler(IRepairCycleStore store, ISoftwareRepairer repairer, IModelCatalog catalog,
    IActivityNotifier notifier, TimeProvider clock, ILogger<RepairCycleHandler> logger, Lazy<RepairRecheckService> rechecks, RoleModelService roleModels,
    IWebTestResults webTests) : IJobHandler
{
    public const string JobKind = "engineering.repair";

    public string Kind => JobKind;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
        try
        {
            var work = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation);
            await RequireModelAsync(project, work.Binding, cancellation);
            var request = new SoftwareRepairRequest(project, work.Binding.Model, work.Objective,
                work.Child.Planning.Specification!.Content, work.Child.Planning.LatestPlan!, work.Child.Planning.Architecture,
                work.Child.Sources, work.Binding.AuthorizedPaths, work.Findings,
                EngineeringRunState.ReferenceFor(work.Binding.ChildRunId, RepairCycleBinding.WorkItemIdFor(work.Binding.ProposalId)))
            {
                WebTestResults = await webTests.ForSourceAsync(project, SourceFingerprints.OfAny(work.Child.Sources), cancellation),
            };
            if (work.Binding.DelegatedOrigin is not null || work.Binding.StagedProtocol is not null)
            {
                request = request with
                {
                    ExpectedModelDigest = work.Binding.ModelDigest,
                    RequireCurrentAsync = async token =>
                    {
                        var current = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, token);
                        await RequireModelAsync(project, current.Binding, token);
                    },
                };
            }

            if (work.Binding.StagedProtocol is not null)
            {
                var stages = await StagedRepairCoordinator.GenerateAsync(repairer, request, work.Binding, cancellation);
                cancellation.ThrowIfCancellationRequested();
                await RequireModelAsync(project, work.Binding, cancellation);
                await store.CompleteStagedAsync(project, job.Id, job.BindingSha256, stages, clock.GetUtcNow(), cancellation);
            }
            else
            {
                var result = await repairer.RepairAsync(request, cancellation);
                cancellation.ThrowIfCancellationRequested();
                await RequireModelAsync(project, work.Binding, cancellation);
                await store.CompleteAsync(project, job.Id, job.BindingSha256, result.Changes, result.ResponseSha256,
                    clock.GetUtcNow(), cancellation);
            }
            try
            {
                await notifier.NotifyAsync(project, CancellationToken.None);
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Repair notification failed after durable source commit for job {JobId}.", job.Id);
            }

            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(project, job.Id, interrupted: true, ErrorCode.InferenceLeaseInterrupted);
            throw;
        }
        catch (DomainException error)
        {
            await StopAsync(project, job.Id, interrupted: false, error.Error);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await StopAsync(project, job.Id, interrupted: false, ErrorCode.InternalError);
            throw;
        }
    }

    public bool MayResume(JobContext job) => false; // One approved attempt.

    public bool HasNextStep(JobContext job) =>
        job.ProjectId is not null && job.Payload<RepairCycleJob>().Binding.DelegatedOrigin?.Lineage is not null;

    public async Task AfterSucceededAsync(JobContext job, CancellationToken cancellation)
    {
        var binding = job.Payload<RepairCycleJob>().Binding;
        if (binding.DelegatedOrigin?.Lineage is not null && job.ProjectId is { } project)
        {
            await rechecks.Value.AdmitAfterLineageRepairAsync(project, job.Id, cancellation);
        }
    }

    private async Task RequireModelAsync(ProjectId project, RepairCycleBinding binding, CancellationToken cancellation)
    {
        if (await catalog.DigestAsync(binding.Model, cancellation) != binding.ModelDigest ||
            (binding.DelegatedOrigin?.Lineage is { Admission: > 1 } &&
                await roleModels.InstalledAsync(project, AgentRole.SoftwareEngineer, cancellation) != binding.Model))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
    }

    private async Task StopAsync(ProjectId project, JobId cycle, bool interrupted, ErrorCode error)
    {
        try
        {
            await store.StopAsync(project, cycle, interrupted, error, clock.GetUtcNow(), CancellationToken.None);
            await notifier.NotifyAsync(project, CancellationToken.None);
        }
        catch (DomainException)
        {
            // The cycle was already stopped or its project removed; nothing more can be recorded.
        }
    }
}
