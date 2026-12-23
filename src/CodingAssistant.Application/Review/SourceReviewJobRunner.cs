using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Application.Review;

/// <summary>Shared exact-source workflow; each role supplies its own assessment and completion contract.</summary>
public sealed class SourceReviewJobRunner(ILeadReviewStore store, IModelCatalog catalog, IActivityNotifier notifier, TimeProvider clock,
    RoleModelService roleModels, KnowledgeJobPreparation? knowledge = null, IWebTestResults? webTests = null)
{
    public async Task<JobOutcome> RunAsync<T>(JobContext job, AgentRole role,
        Func<LeadReviewRequest, EngineeringRunStatus, CancellationToken, Task<T>> assess,
        Func<ProjectId, JobId, string?, IReadOnlyList<T>, DateTimeOffset, CancellationToken, Task> complete,
        CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
        try
        {
            if (job.Kind != SourceReviewRoles.JobKind(role))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var binding = job.Payload<LeadReviewBinding>();
            // Reject a stripped or substituted auxiliary grant before any model dispatch,
            // even if the supplied job ID and persisted review binding are otherwise valid.
            if (binding.CoordinationOrigin is not null)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if (binding.Digest(role) != job.BindingSha256)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            var delegated = binding.DelegatedOrigin is not null || binding.LineageOrigin is not null;
            if (binding.KnowledgeGrant is { } grant && (delegated || knowledge is null || grant.Role != role || job.Attempt != 1))
            {
                throw new DomainException(ErrorCode.AgentCapabilityDenied);
            }

            var work = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation, role);
            var results = new List<T>();
            var tested = role == AgentRole.QaEngineer && webTests is not null
                ? await webTests.ForSourceAsync(project, work.Review.SourceSha256, cancellation) : null;
            foreach (var file in work.Source.Sources.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                work = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation, role);
                await RequireModelAsync(project, role, work.Review, binding.LineageOrigin is not null, cancellation);

                var request = new LeadReviewRequest(project, work.Review.Model, SourceReviewRoles.ReferenceFor(job.Id, file.Path, role),
                    work.Objective, work.Source.Planning.Specification!.Content, work.Source.Planning.LatestPlan!,
                    work.Source.Planning.Architecture, work.Review.SourceSha256, file, work.Source.Sources,
                    async (attempt, category) =>
                    {
                        _ = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation, role);
                        await RequireModelAsync(project, role, work.Review, binding.LineageOrigin is not null, cancellation);
                        await RecordRejectionAsync(project, job.Id, role, file.Path, attempt, category, cancellation);
                    })
                {
                    WebTestResults = tested,
                    OnEvidenceLeftOut = async count =>
                    {
                        _ = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation, role);
                        await RequireModelAsync(project, role, work.Review, binding.LineageOrigin is not null, cancellation);
                        await RecordLeftOutAsync(project, job.Id, file.Path, count, cancellation);
                    },
                };
                if (delegated)
                {
                    request = request with
                    {
                        ExpectedModelDigest = work.Review.ModelDigest,
                        RequireCurrentAsync = async token =>
                        {
                            var current = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, token, role);
                            await RequireModelAsync(project, role, current.Review, binding.LineageOrigin is not null, token);
                        },
                    };
                }

                if (binding.KnowledgeGrant is { } approved)
                {
                    var identity = KnowledgeJobWorkIdentity.ReviewFile(approved, work.Review, work.Source, file);
                    request = request with
                    {
                        Knowledge = await knowledge!.RetrieveAsync(project, approved, identity, request.ReferenceId,
                            request.SourceSha256, RequireKnowledgeCurrentAsync, cancellation),
                    };

                    async Task RequireKnowledgeCurrentAsync(CancellationToken token)
                    {
                        var current = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, token, role);
                        await RequireModelAsync(project, role, current.Review, lineage: false, token);
                        if (KnowledgeJobWorkIdentity.ReviewFile(approved, current.Review, current.Source, file) != identity)
                        {
                            throw new DomainException(ErrorCode.SourceChanged);
                        }
                    }
                }

                results.Add(await assess(request, work.Source.Run.Status, cancellation));
                if (request.Knowledge is { } invocation)
                {
                    await invocation.RequireCurrentAsync(cancellation);
                }
            }

            cancellation.ThrowIfCancellationRequested();
            await RequireModelAsync(project, role, work.Review, binding.LineageOrigin is not null, cancellation);

            await complete(project, job.Id, job.BindingSha256, results, clock.GetUtcNow(), cancellation);
            await notifier.NotifyAsync(project, CancellationToken.None);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(project, job.Id, role, LeadReviewState.Interrupted, null);
            throw;
        }
        catch (DomainException error)
        {
            await StopAsync(project, job.Id, role, LeadReviewState.Failed, error.Error);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await StopAsync(project, job.Id, role, LeadReviewState.Failed, ErrorCode.InternalError);
            throw;
        }
    }

    internal async Task<JobOutcome> RunCoordinatedLeadAsync(JobContext job, ILeadSourceReviewer reviewer,
        CoordinationLeadAdmissionService authority, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        try
        {
            var binding = await authority.RequireAsync(job, false, cancellation);
            var work = await authority.RequireWorkAsync(job, cancellation);
            var candidates = new List<CoordinatedLeadCandidate>();
            foreach (var file in work.Source.Sources.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                work = await authority.RequireWorkAsync(job, cancellation);
                var current = work.Source.Sources.SingleOrDefault(f => f.Path == file.Path && f.Sha256 == file.Sha256)
                    ?? throw new DomainException(ErrorCode.SourceChanged);
                var round = new CoordinationLeadRound(job, binding, current.Path, current.Sha256);
                var invocation = new CoordinationLeadInvocation(round, current, authority);
                var request = new LeadReviewRequest(project, binding.Model, round.ReferenceId, work.Objective,
                    work.Source.Planning.Specification!.Content, work.Source.Planning.RequireCurrentApprovedPlan(),
                    work.Source.Planning.Architecture, binding.SourceSha256, current, work.Source.Sources,
                    async (attempt, category) =>
                    {
                        await invocation.RequireCurrentAsync(cancellation);
                        await RecordRejectionAsync(project, job.Id, AgentRole.LeadSoftwareEngineer, current.Path, attempt, category, cancellation);
                    })
                {
                    Coordination = invocation,
                };
                await invocation.RequireCurrentAsync(cancellation);
                var result = await reviewer.ReviewAsync(request, cancellation);
                await invocation.RequireCurrentAsync(cancellation);
                candidates.Add(new(result, invocation.RequireAccepted(result)));
            }

            var receipt = await authority.CompleteAsync(job, candidates, cancellation);
            await authority.RequireCommittedAsync(job, receipt, cancellation);
            await notifier.NotifyAsync(project, CancellationToken.None);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(project, job.Id, AgentRole.LeadSoftwareEngineer, LeadReviewState.Interrupted, null);
            throw;
        }
        catch (DomainException error)
        {
            await StopAsync(project, job.Id, AgentRole.LeadSoftwareEngineer, LeadReviewState.Failed, error.Error);
            return JobOutcome.Failure(error.Error);
        }
        catch
        {
            await StopAsync(project, job.Id, AgentRole.LeadSoftwareEngineer, LeadReviewState.Failed, ErrorCode.InternalError);
            throw;
        }
    }

    internal async Task<JobOutcome> RunCoordinatedQaAsync(JobContext job, IQaSourceReviewer reviewer,
        CoordinationLeadAdmissionService authority, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        try
        {
            var binding = await authority.RequireAsync(job, false, cancellation);
            var work = await authority.RequireWorkAsync(job, cancellation);
            var candidates = new List<CoordinatedQaCandidate>();
            foreach (var file in work.Source.Sources.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                work = await authority.RequireWorkAsync(job, cancellation);
                var current = work.Source.Sources.SingleOrDefault(f => f.Path == file.Path && f.Sha256 == file.Sha256)
                    ?? throw new DomainException(ErrorCode.SourceChanged);
                var round = new CoordinationLeadRound(job, binding, current.Path, current.Sha256);
                // Only original approved requirements and source enter QA's prompt.
                // Lead's disposition and findings are authority evidence, not QA input.
                var snapshot = new LeadReviewRequest(project, binding.Model, round.ReferenceId, work.Objective,
                    work.Source.Planning.Specification!.Content, work.Source.Planning.RequireCurrentApprovedPlan(),
                    work.Source.Planning.Architecture, binding.SourceSha256, current, work.Source.Sources,
                    async (attempt, category) =>
                    {
                        await authority.RequireRoundAsync(round, cancellation);
                        await RecordRejectionAsync(project, job.Id, AgentRole.QaEngineer, current.Path, attempt, category, cancellation);
                    })
                {
                    OnEvidenceLeftOut = async count =>
                    {
                        await authority.RequireRoundAsync(round, cancellation);
                        await RecordLeftOutAsync(project, job.Id, current.Path, count, cancellation);
                    },
                };
                var invocation = new CoordinationLeadInvocation(round, current, authority, snapshot.ReviewedSource());
                var request = new QaReviewRequest(snapshot with { Coordination = invocation }, work.Source.Run.Status);
                await invocation.RequireCurrentAsync(cancellation);
                var result = await reviewer.ReviewAsync(request, cancellation);
                await invocation.RequireCurrentAsync(cancellation);
                candidates.Add(new(result, invocation.RequireAccepted(result)));
            }

            var receipt = await authority.CompleteQaAsync(job, candidates, cancellation);
            await authority.RequireCommittedAsync(job, receipt, cancellation);
            await notifier.NotifyAsync(project, CancellationToken.None);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(project, job.Id, AgentRole.QaEngineer, LeadReviewState.Interrupted, null);
            throw;
        }
        catch (DomainException error)
        {
            await StopAsync(project, job.Id, AgentRole.QaEngineer, LeadReviewState.Failed, error.Error);
            return JobOutcome.Failure(error.Error);
        }
        catch
        {
            await StopAsync(project, job.Id, AgentRole.QaEngineer, LeadReviewState.Failed, ErrorCode.InternalError);
            throw;
        }
    }

    private async Task RequireModelAsync(ProjectId project, AgentRole role, LeadReviewRun review, bool lineage,
        CancellationToken cancellation)
    {
        if (await catalog.DigestAsync(review.Model, cancellation) != review.ModelDigest ||
            (lineage && await roleModels.InstalledAsync(project, role, cancellation) != review.Model))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
    }

    private async Task RecordRejectionAsync(ProjectId project, JobId id, AgentRole role, string path, int attempt,
        string category, CancellationToken cancellation)
    {
        await store.RecordRejectionAsync(project, id, path, attempt, category, clock.GetUtcNow(), cancellation, role);
        await notifier.NotifyAsync(project, CancellationToken.None);
    }

    private async Task RecordLeftOutAsync(ProjectId project, JobId id, string path, int count, CancellationToken cancellation)
    {
        await store.RecordEvidenceLeftOutAsync(project, id, path, count, clock.GetUtcNow(), cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
    }

    private async Task StopAsync(ProjectId project, JobId id, AgentRole role, LeadReviewState state, ErrorCode? error)
    {
        try
        {
            if (await store.StopAsync(project, id, state, error, clock.GetUtcNow(), CancellationToken.None, role))
            {
                await notifier.NotifyAsync(project, CancellationToken.None);
            }
        }
        catch (DomainException)
        {
            // A deleted project or already-closed review cannot be resumed.
        }
    }
}
