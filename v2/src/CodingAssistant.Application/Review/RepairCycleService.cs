using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Review;

/// <summary>
/// The owner's explicit authorization of one bounded repair: the exact classified proposal, its snapshot hash, and an
/// exact subset of its classified implementation-defect paths. Candidate paths alone never authorize a write.
/// </summary>
public sealed record RepairCycleRequest(string? ProposalId, string? ProposalSha256, IReadOnlyList<string>? Paths,
    bool OwnerAuthorized);

/// <summary>One repair cycle, read back from its durable job, its inherited source child run and its evidence.</summary>
public sealed record RepairCycleView(string Id, string ProjectId, string RunId, string ParentRunId, string ProposalId,
    string Model, IReadOnlyList<string> Paths, string ParentSourceSha256, string SourceSha256, string JobState,
    string RunStatus, string Phase, string? ErrorCode, string BindingSha256, DateTimeOffset CreatedUtc, bool Current)
{
    /// <summary>Write authority exists only while the admitted repair is still in flight.</summary>
    public bool SourceWriteAuthorized => RunStatus == EngineeringRunStatus.Running.ToString();

    /// <summary>A repair never closes its findings; only an independent recheck may (not yet implemented).</summary>
    public string FindingsState => "Open";

    public bool Verified => false;

    public bool ExecutionEnabled => false;
}

/// <summary>Whether an admission created a new cycle or replayed an exact current one.</summary>
public sealed record RepairCycleAdmission(JobId Cycle, bool Created);

/// <summary>The exact authority and source of one in-flight repair, recaptured before inference and before saving.</summary>
public sealed record RepairCycleWork(RepairCycleBinding Binding, EngineeringRunState Child, string Objective,
    IReadOnlyList<EngineeringFinding> Findings);

public sealed record RepairRecheckFinding(string ReviewId, int FindingIndex, EngineeringFinding Finding);

public sealed record RepairRecheckWork(RepairCycleBinding Binding, EngineeringRunState Child, string Objective,
    IReadOnlyList<RepairRecheckFinding> Findings);

public interface IRepairCycleStore
{
    /// <summary>Recaptures a succeeded repair's exact evidence for a recheck. Nothing is written.</summary>
    Task<RepairRecheckWork> RequireRecheckAsync(ProjectId project, JobId cycle, CancellationToken cancellation);

    // Admission, the repair child, its job and activity are created in one transaction.
    Task<RepairCycleAdmission> AdmitAsync(ProjectId project, RepairCycleRequest request, string model, string modelDigest,
        DateTimeOffset now, CancellationToken cancellation);

    Task<RepairCycleView?> LatestAsync(ProjectId project, CancellationToken cancellation);

    Task<RepairCycleView> GetAsync(ProjectId project, JobId cycle, CancellationToken cancellation);

    Task<RepairCycleWork> RequireWorkAsync(ProjectId project, JobId cycle, string? binding, CancellationToken cancellation);

    Task CompleteAsync(ProjectId project, JobId cycle, string? binding, EngineeringChangeSet changes, string responseSha256,
        DateTimeOffset now, CancellationToken cancellation);

    Task StopAsync(ProjectId project, JobId cycle, bool interrupted, ErrorCode error, DateTimeOffset now,
        CancellationToken cancellation);
}

public sealed class RepairCycleService(IRepairCycleStore store, EngineeringService engineering, JobRunner jobs,
    RoleModelService roleModels, IModelCatalog catalog, IActivityNotifier notifier, TimeProvider clock,
    IRepairRechecker rechecker)
{
    public const int MaxRepairFiles = 3;

    public async Task<RepairCycleView> AdmitAsync(ProjectId project, RepairCycleRequest request, CancellationToken cancellation)
    {
        if (!request.OwnerAuthorized)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = HexId.Require(request.ProposalId);
        _ = Sha256Hex.Parse(request.ProposalSha256);
        var paths = request.Paths ?? [];
        if (paths.Count is < 1 or > MaxRepairFiles || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count ||
            paths.Any(path => !SourceRules.IsSafePath(path)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        // The Software Engineer's configured model and its observed digest; never a request override.
        var model = await roleModels.ResolveAsync(project, AgentRole.SoftwareEngineer, cancellation);
        if (!(await catalog.ListAsync(cancellation)).Contains(model, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.ModelNotInstalled);
        }

        var digest = await catalog.DigestAsync(model, cancellation);
        if (!Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        var admission = await store.AdmitAsync(project, request, model, digest!, clock.GetUtcNow(), cancellation);
        if (admission.Created)
        {
            await jobs.SchedulePersistedAsync(admission.Cycle, CancellationToken.None);
            await notifier.NotifyAsync(project, CancellationToken.None);
        }

        return await store.GetAsync(project, admission.Cycle, cancellation);
    }

    /// <summary>
    /// Rechecks the repair's original findings. A finding whose cited excerpt remains is NotAddressed without a model call;
    /// the rest go to the origin's Lead or QA role. No verdict closes a finding: every finding stays Open.
    /// </summary>
    public async Task<RepairRecheckView> RecheckAsync(ProjectId project, string cycleId, RepairRecheckRequest request,
        CancellationToken cancellation)
    {
        if (!request.OwnerAuthorized)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var work = await store.RequireRecheckAsync(project, JobId.Parse(cycleId), cancellation);
        var gated = work.Findings.Select(f => (Finding: f,
            Gate: RepairRecheckGate.Evaluate(f.Finding, work.Child.Sources, work.Binding.AuthorizedPaths))).ToArray();
        var verdicts = new Dictionary<string, string>(StringComparer.Ordinal);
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

            var reference = EngineeringRunState.ReferenceFor(work.Binding.ChildRunId, "recheck:" + cycleId + ":" + origin);
            var answers = await rechecker.VerifyAsync(new RepairRecheckInput(project, role, model, digest!, reference,
                work.Objective, items, work.Child.Sources), cancellation);
            foreach (var answer in answers)
            {
                verdicts[answer.ReviewId + "#" + answer.FindingIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)] = answer.Verdict;
            }
        }

        var findings = gated.Select(g =>
        {
            var key = g.Finding.ReviewId + "#" + g.Finding.FindingIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var verdict = g.Gate switch
            {
                RepairRecheckGate.Passed => verdicts.GetValueOrDefault(key, "UnableToDetermine"),
                RepairRecheckGate.OutOfScope => "NotChecked",
                _ => "NotAddressed",
            };
            return new RepairRecheckFindingView(g.Finding.ReviewId, g.Finding.FindingIndex, g.Finding.Finding.Origin,
                g.Finding.Finding.Path, g.Gate, verdict, "Open");
        }).ToArray();
        return new RepairRecheckView(cycleId, findings);
    }

    public Task<RepairCycleView?> LatestAsync(ProjectId project, CancellationToken cancellation) =>
        store.LatestAsync(project, cancellation);

    public Task<RepairCycleView> GetAsync(ProjectId project, string cycleId, CancellationToken cancellation) =>
        store.GetAsync(project, JobId.Parse(cycleId), cancellation);

    /// <summary>Records the owner's stop on the inherited child before signalling its job, so a late reply cannot save.</summary>
    public async Task<RepairCycleView> CancelAsync(ProjectId project, string cycleId, CancellationToken cancellation)
    {
        var cycle = await store.GetAsync(project, JobId.Parse(cycleId), cancellation);
        await engineering.CancelAsync(project, cycle.RunId, cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
        return await store.GetAsync(project, JobId.Parse(cycleId), cancellation);
    }
}
