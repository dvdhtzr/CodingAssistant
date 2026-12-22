using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Collaboration;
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
/// Runs one admitted recheck as a durable job. Deterministic gating first; only gate-passing findings reach the origin's
/// Lead or QA role, outside any transaction. Verdicts are written once; no verdict closes a finding.
/// </summary>
public sealed class RepairRecheckHandler(IRepairRecheckStore store, IRepairRechecker rechecker, RoleModelService roleModels,
    IModelCatalog catalog, IActivityNotifier notifier, RepairRecoveryService recovery, TimeProvider clock,
    ILogger<RepairRecheckHandler> logger, LineageRecheckExecutor lineage, ILineageRepairStore lineageStore,
    Lazy<LineageChildReviewService> childReviews) : IJobHandler
{
    public const string JobKind = "engineering.recheck";

    public string Kind => JobKind;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
        try
        {
            var work = await store.RequireWorkAsync(project, job.Id, job.BindingSha256, cancellation);
            if (work.Binding.DelegatedOrigin?.Lineage is not null)
            {
                await lineage.RunAsync(job, work, cancellation);
            }
            else
            {
                var findings = await VerdictsAsync(project, job.Id, work, cancellation);
                await store.CompleteAsync(project, job.Id, job.BindingSha256, findings, clock.GetUtcNow(), cancellation);
            }
            await notifier.NotifyAsync(project, CancellationToken.None);
            try
            {
                if (work.Binding.DelegatedOrigin is null)
                {
                    await recovery.RecoverAfterCompletionAsync(project, work.Binding.ProposalId, cancellation);
                }
            }
            catch (Exception ex) when (ex is not DomainException and not OperationCanceledException)
            {
                logger.LogError(ex, "Repair recovery failed after recheck {JobId} completed; verdicts retained.", job.Id);
            }

            return JobOutcome.Success;
        }
        catch (DomainException error)
        {
            return JobOutcome.Failure(error.Error);
        }
    }

    // The child lineage is part of the payload only when an approved repair lineage may continue.
    public bool HasNextStep(JobContext job) => job.Payload<RepairRecheckJob>().ChildLineageSha256 is not null;

    public async Task AfterSucceededAsync(JobContext job, CancellationToken cancellation)
    {
        var project = job.ProjectId ?? throw new DomainException(ErrorCode.InvalidInput);
        if (await lineageStore.HandoffAfterRecheckAsync(project, job.Id, job.BindingSha256, cancellation))
        {
            try
            {
                await childReviews.Value.AdvanceAsync(project, job.Id, AgentRole.LeadSoftwareEngineer, cancellation);
            }
            finally
            {
                await notifier.NotifyAsync(project, CancellationToken.None);
            }
        }
    }

    private async Task<IReadOnlyList<RepairRecheckFindingView>> VerdictsAsync(ProjectId project, JobId recheck,
        RepairRecheckWork work, CancellationToken cancellation)
    {
        var gated = work.Findings.Select(f => (Finding: f,
            Gate: RepairRecheckGate.Evaluate(f.Finding, work.Child.Sources, work.Binding.AuthorizedPaths))).ToArray();
        var verdicts = new Dictionary<(string ReviewId, string Path, int Index), string>();
        var observations = new Dictionary<(string ReviewId, string Path, int Index), OrdinaryRecheckObservation>();
        foreach (var (origin, role) in new[] { ("LeadSoftwareEngineer", AgentRole.LeadSoftwareEngineer), ("QaEngineer", AgentRole.QaEngineer) })
        {
            var items = gated.Where(g => g.Gate == RepairRecheckGate.Passed && g.Finding.Finding.Origin == origin)
                .Select(g => new RepairRecheckItem(g.Finding.ReviewId, g.Finding.FindingIndex, g.Finding.Finding.Path,
                    g.Finding.Finding.Severity, g.Finding.Finding.Requirement, g.Finding.Finding.Evidence, g.Finding.Finding.Recommendation))
                .ToArray();
            if (items.Length == 0)
            {
                continue;
            }

            var model = await roleModels.ResolveAsync(project, role, cancellation);
            if (!(await catalog.ListAsync(cancellation)).Contains(model, StringComparer.Ordinal))
            {
                throw new DomainException(ErrorCode.ModelNotInstalled);
            }

            var digest = await catalog.DigestAsync(model, cancellation);
            if (!Sha256Hex.IsValid(digest))
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            // Finding indices are per file, not per review. Partition multi-file work
            // so the existing wire protocol never receives ambiguous identities.
            var groups = items.GroupBy(item => item.Path, StringComparer.Ordinal).ToArray();
            foreach (var group in groups)
            {
                var batch = group.ToArray();
                var reference = OrdinaryRecheckReference.For(work.Binding.ChildRunId, recheck, origin, group.Key, groups.Length);
                var answers = await rechecker.VerifyAsync(new RepairRecheckInput(project, role, model, digest!, reference,
                    work.Objective, batch, work.Child.Sources)
                {
                    ObservationJobId = recheck.Value,
                }, cancellation);
                if (answers.Count != batch.Length || answers.Select(answer => (answer.ReviewId, answer.FindingIndex)).Distinct().Count() != batch.Length ||
                    answers.Any(answer => !batch.Any(item => item.ReviewId == answer.ReviewId && item.FindingIndex == answer.FindingIndex)))
                {
                    throw new DomainException(ErrorCode.ModelOutputRejected);
                }

                foreach (var answer in answers)
                {
                    var key = (answer.ReviewId, group.Key, answer.FindingIndex);
                    verdicts.Add(key, answer.Verdict);
                    if (answer.ObservedTransport is { } proof && proof.ModelDigest == digest && work.LineageSha256 is { } lineageHash)
                    {
                        observations.Add(key, new(proof.LeaseId, model, proof.ModelDigest, proof.ResponseSha256,
                            Sha256Hex.Of(reference).Value, work.Child.SourceFingerprint(), lineageHash));
                    }
                }
            }
        }

        return gated.Select(g => new RepairRecheckFindingView(g.Finding.ReviewId, g.Finding.FindingIndex, g.Finding.Finding.Origin,
            g.Finding.Finding.Path, g.Gate, VerdictFor(g.Gate, verdicts.GetValueOrDefault((g.Finding.ReviewId, g.Finding.Finding.Path, g.Finding.FindingIndex))),
            "Open", Observation: observations.GetValueOrDefault((g.Finding.ReviewId, g.Finding.Finding.Path, g.Finding.FindingIndex)))).ToArray();
    }

    private static string VerdictFor(string gate, string? modelVerdict) => gate switch
    {
        RepairRecheckGate.Passed => modelVerdict ?? "UnableToDetermine",
        RepairRecheckGate.OutOfScope => "NotChecked",
        _ => "NotAddressed",
    };
}
