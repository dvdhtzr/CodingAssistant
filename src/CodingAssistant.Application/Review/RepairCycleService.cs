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
    bool OwnerAuthorized, string? Strategy = null, string? StagedProtocol = null,
    string? TriageSha256 = null, int? TriageRevision = null,
    string? FailedCycleId = null, string? SuccessorConfirmation = null);

/// <summary>One repair cycle, read back from its durable job, its inherited source child run and its evidence.</summary>
public sealed record RepairCycleView(string Id, string ProjectId, string RunId, string ParentRunId, string ProposalId,
    string Model, IReadOnlyList<string> Paths, string ParentSourceSha256, string SourceSha256, string JobState,
    string RunStatus, string Phase, string? ErrorCode, string BindingSha256, DateTimeOffset CreatedUtc, bool Current, string? GrantId = null, bool DelegatedAuthorityCurrent = false, string? StagedProtocol = null)
{
    /// <summary>Write authority exists only while the admitted repair is still in flight.</summary>
    public bool SourceWriteAuthorized => RunStatus == EngineeringRunStatus.Running.ToString() &&
        (GrantId is null || DelegatedAuthorityCurrent);

    /// <summary>A repair never closes its findings; only an independent recheck may (not yet implemented).</summary>
    public string FindingsState => "Open";

    public bool Verified => false;

    public bool ExecutionEnabled => false;
}

/// <summary>Whether an admission created a new cycle or replayed an exact current one.</summary>
public sealed record RepairCycleAdmission(JobId Cycle, bool Created);

/// <summary>Read-only failed-sibling evidence for a separate, exact owner confirmation. Not a grant.</summary>
public sealed record StagedSuccessorPreview(string ProjectId, string FailedCycleId, string FailedChildRunId,
    string FailedBindingSha256, string FailedEvidenceSha256, string ParentRunId, string ParentSourceSha256,
    string ProposalId, string ProposalSha256, string TriageSha256, int TriageRevision, IReadOnlyList<string> Paths,
    string Model, string ModelDigest, string Confirmation);

/// <summary>The exact authority and source of one in-flight repair, recaptured before inference and before saving.</summary>
public sealed record RepairCycleWork(RepairCycleBinding Binding, EngineeringRunState Child, string Objective,
    IReadOnlyList<EngineeringFinding> Findings);

/// <summary>One finding a recheck must judge, with the owner's own classification of it when there is one.</summary>
public sealed record RepairRecheckFinding(string ReviewId, int FindingIndex, EngineeringFinding Finding,
    string? Classification = null);

public sealed record RepairRecheckWork(RepairCycleBinding Binding, EngineeringRunState Child, string Objective,
    IReadOnlyList<RepairRecheckFinding> Findings, string? LineageSha256 = null);

public interface IRepairCycleStore
{
    /// <summary>Recaptures a succeeded repair's exact evidence for a recheck. Nothing is written.</summary>
    Task<RepairRecheckWork> RequireRecheckAsync(ProjectId project, JobId cycle, CancellationToken cancellation);

    // Admission, the repair child, its job and activity are created in one transaction.
    Task<RepairCycleAdmission> AdmitAsync(ProjectId project, RepairCycleRequest request, string model, string modelDigest,
        DateTimeOffset now, CancellationToken cancellation);

    Task<RepairCycleAdmission> AdmitDelegatedAsync(ProjectId project, string sessionId, DelegatedRepairRequest request,
        string model, string modelDigest, DateTimeOffset now, CancellationToken cancellation);

    Task<IReadOnlyList<RepairCycleView>> ListAsync(ProjectId project, CancellationToken cancellation);

    Task<RepairCycleView?> LatestAsync(ProjectId project, CancellationToken cancellation);

    Task<RepairCycleView> GetAsync(ProjectId project, JobId cycle, CancellationToken cancellation);

    Task<StagedSuccessorPreview> PreviewStagedSuccessorAsync(ProjectId project, JobId failedCycle, CancellationToken cancellation);

    Task<RepairCycleWork> RequireWorkAsync(ProjectId project, JobId cycle, string? binding, CancellationToken cancellation);

    Task CompleteAsync(ProjectId project, JobId cycle, string? binding, EngineeringChangeSet changes, string responseSha256,
        DateTimeOffset now, CancellationToken cancellation);

    Task CompleteStagedAsync(ProjectId project, JobId cycle, string? binding, IReadOnlyList<StagedRepairReply> stages,
        DateTimeOffset now, CancellationToken cancellation);

    Task StopAsync(ProjectId project, JobId cycle, bool interrupted, ErrorCode error, DateTimeOffset now,
        CancellationToken cancellation);
}

public sealed class RepairCycleService(IRepairCycleStore store, EngineeringService engineering, JobRunner jobs,
    RoleModelService roleModels, IModelCatalog catalog, IActivityNotifier notifier, TimeProvider clock)
{
    public const int MaxRepairFiles = 3;

    public async Task<RepairCycleView> AdmitAsync(ProjectId project, RepairCycleRequest request, CancellationToken cancellation)
    {
        if (!request.OwnerAuthorized)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return await AdmitCoreAsync(project, request, null, null, cancellation);
    }

    public Task<RepairCycleView> AdmitDelegatedAsync(ProjectId project, string sessionId, DelegatedRepairRequest request,
        CancellationToken cancellation)
    {
        _ = HexId.Require(sessionId);
        _ = HexId.Require(request.GrantId);
        _ = HexId.Require(request.DecisionId);
        _ = Sha256Hex.Parse(request.GrantSha256);
        _ = Sha256Hex.Parse(request.TriageSha256);
        if (request.TriageRevision < 1)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return AdmitCoreAsync(project, new RepairCycleRequest(request.ProposalId, request.ProposalSha256, request.Paths, false),
            sessionId, request, cancellation);
    }

    private async Task<RepairCycleView> AdmitCoreAsync(ProjectId project, RepairCycleRequest request,
        string? sessionId, DelegatedRepairRequest? delegated, CancellationToken cancellation)
    {
        _ = HexId.Require(request.ProposalId);
        _ = Sha256Hex.Parse(request.ProposalSha256);
        if (!RepairStrategies.IsKnown(request.Strategy ?? RepairStrategies.Primary))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var paths = request.Paths ?? [];
        if (paths.Count is < 1 or > MaxRepairFiles || paths.Distinct(StringComparer.Ordinal).Count() != paths.Count ||
            paths.Any(path => !SourceRules.IsSafePath(path)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (request.StagedProtocol is not null && (request.StagedProtocol != StagedRepairProtocol.Version ||
            delegated is not null || !request.OwnerAuthorized || request.Strategy is not (null or RepairStrategies.Primary) ||
            paths.Count < 2 || !Sha256Hex.IsValid(request.TriageSha256) || request.TriageRevision is not > 0))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if ((request.FailedCycleId is null) != (request.SuccessorConfirmation is null) ||
            (request.FailedCycleId is not null && (request.StagedProtocol != StagedRepairProtocol.Version ||
                !HexId.IsValid(request.FailedCycleId) || request.SuccessorConfirmation is not { Length: 98 })))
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

        var admission = delegated is null
            ? await store.AdmitAsync(project, request, model, digest!, clock.GetUtcNow(), cancellation)
            : await store.AdmitDelegatedAsync(project, sessionId!, delegated, model, digest!, clock.GetUtcNow(), cancellation);
        if (admission.Created)
        {
            await jobs.SchedulePersistedAsync(admission.Cycle, CancellationToken.None);
            await notifier.NotifyAsync(project, CancellationToken.None);
        }

        return await store.GetAsync(project, admission.Cycle, cancellation);
    }

    public Task<IReadOnlyList<RepairCycleView>> ListAsync(ProjectId project, CancellationToken cancellation) =>
        store.ListAsync(project, cancellation);

    public Task<RepairCycleView?> LatestAsync(ProjectId project, CancellationToken cancellation) =>
        store.LatestAsync(project, cancellation);

    public Task<RepairCycleView> GetAsync(ProjectId project, string cycleId, CancellationToken cancellation) =>
        store.GetAsync(project, JobId.Parse(cycleId), cancellation);

    public Task<StagedSuccessorPreview> PreviewStagedSuccessorAsync(ProjectId project, string failedCycleId, CancellationToken cancellation) =>
        store.PreviewStagedSuccessorAsync(project, JobId.Parse(failedCycleId), cancellation);

    /// <summary>Records the owner's stop on the inherited child before signalling its job, so a late reply cannot save.</summary>
    public async Task<RepairCycleView> CancelAsync(ProjectId project, string cycleId, CancellationToken cancellation)
    {
        var cycle = await store.GetAsync(project, JobId.Parse(cycleId), cancellation);
        await engineering.CancelAsync(project, cycle.RunId, cancellation);
        await notifier.NotifyAsync(project, CancellationToken.None);
        return await store.GetAsync(project, JobId.Parse(cycleId), cancellation);
    }
}
