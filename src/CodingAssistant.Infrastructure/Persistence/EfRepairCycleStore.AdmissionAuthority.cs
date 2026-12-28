using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Who authorized a repair: the owner, a one-time grant, or an approved repair lineage.</summary>
internal sealed partial class EfRepairCycleStore
{
    /// <summary>One repair request, read inside the admission transaction.</summary>
    private sealed record AdmissionInput(AppDbContext Context, ProjectId Project, RepairCycleRequest Request, string? SessionId,
        DelegatedRepairRequest? Delegated, RepairProposal Proposal, string[] Paths, string Model, string ModelDigest);

    /// <summary>The authority found for a request. A replay means this exact request already has a job.</summary>
    private sealed record RepairAuthority(DelegatedRepairAuthorization? Grant = null, LineageRepairAuthorization? Lineage = null,
        LineageConvergenceDecision? Convergence = null, RepairCycleAdmission? Replay = null);

    private static string[] RequirePaths(IReadOnlyList<string>? requested)
    {
        if (requested is not { Count: >= 1 and <= RepairCycleService.MaxRepairFiles } ||
            requested.Distinct(StringComparer.Ordinal).Count() != requested.Count ||
            requested.Any(path => !SourceRules.IsSafePath(path)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return [.. requested.OrderBy(p => p, StringComparer.Ordinal)];
    }

    private static void RequireStagedRequest(AdmissionInput input, string strategy)
    {
        if (input.Request.StagedProtocol is not null && (input.Request.StagedProtocol != StagedRepairProtocol.Version ||
            input.Delegated is not null || !input.Request.OwnerAuthorized || strategy != RepairStrategies.Primary ||
            input.Paths.Length < 2 || input.Request.TriageSha256 != input.Proposal.TriageSha256 ||
            input.Request.TriageRevision != input.Proposal.Revision))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    /// <summary>Reads the failed staged cycle that the owner confirmed this request may follow.</summary>
    private static async Task<StagedRepairSuccessor?> SuccessorAsync(AdmissionInput input, string? latestRunId,
        CancellationToken cancellation)
    {
        if (input.Request.FailedCycleId is null && input.Request.SuccessorConfirmation is null)
        {
            return null;
        }

        if (input.Delegated is not null || input.Request.StagedProtocol != StagedRepairProtocol.Version ||
            input.Request.FailedCycleId is null || input.Request.SuccessorConfirmation is null)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var prior = await CaptureStagedSuccessorAsync(input.Context, input.Project, JobId.Parse(input.Request.FailedCycleId), cancellation);
        var successor = prior.Origin;
        if (input.Request.SuccessorConfirmation != successor.Confirmation() || prior.Binding.ChildRunId != latestRunId ||
            prior.Binding.ProposalId != input.Proposal.Id || prior.Binding.ProposalSha256 != input.Proposal.SnapshotSha256 ||
            prior.Binding.TriageSha256 != input.Proposal.TriageSha256 || prior.Binding.TriageRevision != input.Proposal.Revision ||
            prior.Binding.Model != input.Model || prior.Binding.ModelDigest != input.ModelDigest ||
            !prior.Binding.AuthorizedPaths.SequenceEqual(input.Paths, StringComparer.Ordinal) ||
            await input.Context.Jobs.CountAsync(job => job.ProjectId == input.Project && job.Kind == RepairCycleHandler.JobKind, cancellation) != 1)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        return successor;
    }

    private static Task<RepairAuthority> AuthorityAsync(AdmissionInput input, CancellationToken cancellation) =>
        input.Delegated switch
        {
            { Lineage: true } => LineageAuthorityAsync(input, cancellation),
            not null => GrantAuthorityAsync(input, cancellation),
            null => Task.FromResult(new RepairAuthority()),
        };

    private static async Task<RepairAuthority> LineageAuthorityAsync(AdmissionInput input, CancellationToken cancellation)
    {
        var lineage = await EfLineageRepairStore.FindAsync(input.Context, input.Project, HexId.Require(input.Delegated!.GrantId), cancellation);
        if (lineage.ApprovalSha256 != input.Delegated.GrantSha256 ||
            input.Proposal.TriageSha256 != input.Delegated.TriageSha256 || input.Proposal.Revision != input.Delegated.TriageRevision)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var approval = lineage.Approval();
        var entries = lineage.Admissions();
        // Exact historical replay returns the same job, never refunds or reuses a budget slot.
        var consumed = entries.FirstOrDefault(e => e.SessionId == input.SessionId);
        if (consumed is not null)
        {
            var prior = await FindJobAsync(input.Context, input.Project, JobId.Parse(consumed.JobId), cancellation);
            var previous = Read(prior).Binding;
            if (previous.Digest() != consumed.BindingSha256 || prior.BindingSha256 != consumed.BindingSha256 ||
                previous.DelegatedOrigin?.Lineage?.AuthoritySha256 != lineage.ApprovalSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            if (previous.DelegatedOrigin!.DecisionId == input.Delegated!.DecisionId && previous.ProposalId == input.Proposal.Id &&
                previous.TriageSha256 == input.Proposal.TriageSha256 && previous.AuthorizedPaths.SequenceEqual(input.Paths, StringComparer.Ordinal))
            {
                return new(Replay: new(prior.Id, false));
            }

            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await LineageRepairEvidence.RequireRootAsync(input.Context, lineage, cancellation);
        var convergence = await LineageRepairEvidence.ReadAsync(input.Context, lineage, cancellation);
        if (convergence.State != "Ready" || convergence.NextStrategy is null || convergence.RemainingAdmissions < 1)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (entries.Count == 0)
        {
            RequireRootApproval(input, lineage, approval);
        }
        else
        {
            await RequireContinuationAsync(input, lineage, convergence, entries.Count + 1, cancellation);
        }

        return new(Lineage: lineage, Convergence: convergence);
    }

    private static void RequireRootApproval(AdmissionInput input, LineageRepairAuthorization lineage,
        LineageRepairApproval approval)
    {
        if (lineage.RootSessionId != input.SessionId || approval.ProposalId != input.Proposal.Id ||
            approval.ProposalSha256 != input.Proposal.SnapshotSha256 || approval.TriageSha256 != input.Proposal.TriageSha256 ||
            approval.TriageRevision != input.Proposal.Revision)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    /// <summary>A later attempt needs the current handoff and the Technical Lead decision that chose exactly this repair.</summary>
    private static async Task RequireContinuationAsync(AdmissionInput input, LineageRepairAuthorization lineage,
        LineageConvergenceDecision convergence, int admission, CancellationToken cancellation)
    {
        var handoff = await LineageCoordinationEpochStore.ReadCurrentAsync(input.Context, lineage, convergence, cancellation);
        if (handoff is null || handoff.ChildSessionId != input.SessionId)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var session = await EfCollaborationStore.FindAsync(input.Context, input.Project, input.SessionId!, cancellation);
        var (decision, _) = await DelegatedReviewEvidence.ReadDecisionAsync(input.Context, session,
            JobId.Parse(input.Delegated!.DecisionId), cancellation);
        if (decision.Continuation is not { } intent || intent.AuthorizationId != lineage.Id ||
            intent.AuthorizationSha256 != lineage.ApprovalSha256 || intent.Admission != admission ||
            intent.ProposalId != input.Proposal.Id || intent.ProposalSha256 != input.Proposal.SnapshotSha256 ||
            intent.TriageSha256 != input.Proposal.TriageSha256 || intent.TriageRevision != input.Proposal.Revision ||
            intent.Strategy != convergence.NextStrategy || !intent.Paths.SequenceEqual(input.Paths, StringComparer.Ordinal))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await EfLineageContinuationStore.RequireAsync(input.Context, session, intent, cancellation);
    }

    private static async Task<RepairAuthority> GrantAuthorityAsync(AdmissionInput input, CancellationToken cancellation)
    {
        var grant = await EfDelegatedRepairGrantStore.FindAsync(input.Context, input.Project, input.SessionId!,
            HexId.Require(input.Delegated!.GrantId), cancellation);
        if (grant.BindingSha256 != input.Delegated.GrantSha256 || input.Proposal.TriageSha256 != input.Delegated.TriageSha256 ||
            input.Proposal.Revision != input.Delegated.TriageRevision)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        _ = grant.Binding();
        // Consumed grants are history, never a second write admission, even after a failed attempt.
        if (grant.ConsumedJobId is { } previous)
        {
            var prior = await FindJobAsync(input.Context, input.Project, JobId.Parse(previous), cancellation);
            var priorBinding = Read(prior).Binding;
            if (priorBinding.Digest() != prior.BindingSha256 ||
                priorBinding.DelegatedOrigin is not { } origin || origin.GrantId != grant.Id ||
                origin.GrantSha256 != grant.BindingSha256 || origin.SessionId != input.SessionId ||
                origin.DecisionId != input.Delegated!.DecisionId || origin.AdmissionSha256 != grant.AdmissionSha256 ||
                priorBinding.ProposalId != input.Proposal.Id || priorBinding.TriageSha256 != input.Proposal.TriageSha256 ||
                !priorBinding.AuthorizedPaths.SequenceEqual(input.Paths, StringComparer.Ordinal))
            {
                throw new DomainException(ErrorCode.IdempotencyConflict);
            }

            return new(Replay: new(prior.Id, false));
        }

        grant.RequireUnused();
        return new(Grant: grant);
    }

    /// <summary>Records which Technical Lead decision used which authority, or null when the owner authorized the repair.</summary>
    private static async Task<DelegatedRepairOrigin?> DelegatedOriginAsync(AdmissionInput input, RepairAuthority authority,
        PinnedEvidence pinned, CancellationToken cancellation)
    {
        if (authority.Grant is { } grant)
        {
            return await CaptureAsync(grant.Binding());
        }

        if (authority.Lineage is not { } lineage)
        {
            return null;
        }

        var binding = await LineageGrantAsync(input.Context, lineage, input.SessionId!, pinned.Source, cancellation);
        return await CaptureAsync(binding) with
        {
            Lineage = new LineageRepairOrigin(lineage.ApprovalSha256, lineage.Admissions().Count + 1),
        };

        Task<DelegatedRepairOrigin> CaptureAsync(DelegatedRepairGrantBinding binding) =>
            CaptureDelegatedAsync(input.Context, binding, input.Proposal, pinned, input.Paths,
                JobId.Parse(input.Delegated!.DecisionId!), beforeAdmission: true, cancellation);
    }
}
