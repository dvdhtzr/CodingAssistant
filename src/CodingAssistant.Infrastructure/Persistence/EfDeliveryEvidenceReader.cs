using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>One transaction for current planning, latest source, lineage and smoke evidence.
/// Independent review and lineage evidence is reconstructed here; runtime and product acceptance remain explicit blockers.</summary>
internal sealed class EfDeliveryEvidenceReader(IDbContextFactory<AppDbContext> contexts,
    ISourceSmokeScopeInspector inspector, IBehavioralContractInspector behavioralInspector, ModelDefaults defaults, IBehavioralAssertionProjector projector,
    INativePlanReceipts nativePlans) : IDeliveryEvidenceReader
{
    public async Task<DeliveryEvidence> ReadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        _ = await EfProjectStore.FindAsync(context, projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var planning = await EfPlanningStore.LoadAsync(context, projectId, cancellation);
        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id)
            .Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        var source = latest is null ? null :
            await EfEngineeringVerificationReader.ReadAsync(context, projectId, latest, cancellation);
        var evidence = await CollectAsync(context, projectId, planning, latest, source, cancellation);
        await transaction.CommitAsync(cancellation);
        return evidence;
    }

    private async Task<DeliveryEvidence> CollectAsync(AppDbContext context, ProjectId projectId, PlanningState planning,
        string? latest, VerificationSource? source, CancellationToken cancellation)
    {
        var state = source?.State;
        var blockers = new List<string>();
        var plan = ApprovedPlan(planning, blockers);
        var bound = IsBound(state, blockers);
        var lineage = source?.LineageSha256;
        var current = bound && source is { LatestSource: true } && lineage is not null &&
            state is { Run.Status: EngineeringRunStatus.Generated } && state.Sources.Count > 0;
        if (state is not null && lineage is null)
        {
            blockers.Add("SOURCE_LINEAGE_UNPROVEN");
        }

        var outline = plan?.Outline;
        var work = outline?.Tasks.Select(item => new DeliveryWork(item.Id, item.Title,
            bound ? state?.Tasks.SingleOrDefault(task => task.WorkItemId == item.Id)?.Status.ToString() ?? "Pending" : "Pending",
            item.AcceptanceCriteria)).ToArray() ?? [];
        var complete = current && work.Length > 0 && work.All(item => item.State == "Completed");
        if (!complete)
        {
            blockers.Add("IMPLEMENTATION_INCOMPLETE");
        }

        var reviews = await DeliveryReviewEvidence.ReviewsAsync(context, projectId, source, current, cancellation);
        var staticStatus = await StaticStatusAsync(context, projectId, reviews, current ? state?.Run.Id : null, blockers, cancellation);
        var repair = await RepairAsync(context, projectId, source, current, blockers, cancellation);
        var (behavioral, coverage) = await BehaviorAsync(context, projectId, current ? latest : null, blockers, cancellation);

        // Reaching this stage is readiness for a future qualified verification, not permission to run it.
        var awaitingVerification = complete && blockers.Count == 0 && coverage is { MatchesCurrentSavedEvidence: true };
        blockers.Add("QUALIFIED_VERIFICATION_REQUIRED");
        blockers.Add("PRODUCT_ACCEPTANCE_REQUIRED");
        var smoke = await SmokeAsync(context, projectId, source, current, blockers, cancellation);
        var choices = planning.Architecture.ApprovedChoices;
        var profileId = choices.SingleOrDefault(c => c.Topic == "technology-stack")?.RuntimeProfileId;
        var profile = RuntimeProfiles.Find(profileId);
        var acceptance = await DeliveryAcceptanceEvidence.ReadAsync(context, nativePlans, projectId, source, current, coverage, cancellation);
        if (acceptance.NativeCleanupPending)
        {
            blockers.Add("NATIVE_CLEANUP_PENDING");
        }

        var reviewable = state?.HasReviewableSource == true && lineage is not null;
        var stage = !reviewable ? "NOT_STARTED"
            : awaitingVerification && !blockers.Contains("SOURCE_SMOKE_CLEANUP_PENDING", StringComparer.Ordinal) &&
                !acceptance.NativeCleanupPending ? "AWAIT_QUALIFIED_VERIFICATION" : "SOURCE_GENERATED";
        var verification = new DeliveryVerification(current ? staticStatus : "NOT_CURRENT", "NOT_VERIFIED",
            "NOT_VERIFIED", profileId, profile?.QualificationStatus ?? "NO_QUALIFIED_PROFILE",
            profile?.RequiredIndependentTests ?? [], stage);
        var artifacts = state?.Sources.Select(f => new DeliveryArtifact(f.Path, f.Sha256)).ToArray() ?? [];
        return new DeliveryEvidence(projectId.Value, latest, reviewable ? state!.SourceFingerprint() : null,
            lineage, state?.Run.PlanSha256 ?? plan?.PlanSha256,
            state?.Run.SpecificationSha256 ?? plan?.SpecificationSha256,
            state?.Run.ArchitectureSha256 ?? plan?.ArchitectureSha256,
            current, complete, blockers.Distinct(StringComparer.Ordinal).ToArray(), work, smoke, choices,
            outline?.TestStrategy ?? [], outline?.Risks ?? [], verification, artifacts, reviews, repair, behavioral, acceptance, coverage);
    }

    private static ImplementationPlan? ApprovedPlan(PlanningState planning, List<string> blockers)
    {
        try
        {
            return planning.RequireCurrentApprovedPlan();
        }
        catch (DomainException exception)
        {
            blockers.Add(exception.Error.Code);
            return null;
        }
    }

    private static bool IsBound(EngineeringRunState? state, List<string> blockers)
    {
        if (state is null)
        {
            blockers.Add("NO_SOURCE_RUN");
            return false;
        }

        try
        {
            state.RequireBinding();
            return true;
        }
        catch (DomainException exception)
        {
            blockers.Add(exception.Error.Code);
            return false;
        }
    }

    /// <summary>The verdict of both independent reviews. The run id is null when the source is not current.</summary>
    private static async Task<string> StaticStatusAsync(AppDbContext context, ProjectId projectId,
        IReadOnlyList<DeliveryIndependentReview> reviews, string? currentRunId, List<string> blockers, CancellationToken cancellation)
    {
        var status = "INCOMPLETE";
        if (reviews.Count != 2 || reviews.Any(r => !r.Current))
        {
            blockers.Add("INDEPENDENT_REVIEWS_REQUIRED");
        }
        else if (reviews.Any(r => r.BlockingFindings > 0))
        {
            blockers.Add("INDEPENDENT_REVIEW_CONCERNS");
            status = "STATIC_CONCERNS";
        }
        else
        {
            status = "NO_STATIC_BLOCKING_CONCERNS";
        }

        if (currentRunId is null)
        {
            return status;
        }

        // A clean replacement report does not erase earlier unresolved same-source concerns.
        // Disposition is the existing exact-reference owner ledger, not a model's assertion of closure.
        try
        {
            var issues = await EfRepairProposalStore.IssuesForRunAsync(context, projectId, currentRunId, cancellation);
            if (issues.Issues.Any(entry => entry.Issue.State == "Open" && entry.Issue.Finding.Severity is "Major" or "Critical"))
            {
                blockers.Add("UNRESOLVED_STATIC_ISSUES");
                return status == "NO_STATIC_BLOCKING_CONCERNS" ? "STATIC_CONCERNS" : status;
            }

            return status;
        }
        catch (DomainException)
        {
            blockers.Add("STATIC_ISSUE_HISTORY_UNPROVEN");
            return "INCOMPLETE";
        }
    }

    private static async Task<DeliveryLineage?> RepairAsync(AppDbContext context, ProjectId projectId, VerificationSource? source,
        bool current, List<string> blockers, CancellationToken cancellation)
    {
        try
        {
            var repair = await DeliveryReviewEvidence.LineageAsync(context, projectId, source, current, cancellation);
            if (repair is not null && (!repair.Current || repair.State != "StaticConcernsAddressed"))
            {
                blockers.Add("REPAIR_LINEAGE_NOT_CONVERGED");
            }

            return repair;
        }
        catch (DomainException)
        {
            blockers.Add("REPAIR_LINEAGE_UNPROVEN");
            return null;
        }
    }

    private async Task<(BehavioralReviewView? Review, BehavioralCoverageReadback? Coverage)> BehaviorAsync(AppDbContext context,
        ProjectId projectId, string? currentRunId, List<string> blockers, CancellationToken cancellation)
    {
        BehavioralReviewView? review = null;
        BehavioralCoverageReadback? coverage = null;
        if (currentRunId is not null)
        {
            try
            {
                review = await EfBehavioralReviewStore.LatestAsync(context, behavioralInspector, defaults, projectId,
                    currentRunId, cancellation);
            }
            catch (DomainException)
            {
                blockers.Add("BEHAVIORAL_REVIEW_EVIDENCE_UNPROVEN");
            }

            try
            {
                coverage = await EfBehavioralReviewStore.LatestCoverageHistoryAsync(context, behavioralInspector, projector,
                    defaults, projectId, currentRunId, cancellation);
            }
            catch (DomainException)
            {
                blockers.Add("BEHAVIORAL_COVERAGE_EVIDENCE_UNPROVEN");
            }
        }

        if (coverage is not { MatchesCurrentSavedEvidence: true })
        {
            blockers.Add("BEHAVIORAL_CONTRACT_REVIEW_REQUIRED");
        }

        return (review, coverage);
    }

    private async Task<DeliverySmoke[]> SmokeAsync(AppDbContext context, ProjectId projectId, VerificationSource? source,
        bool current, List<string> blockers, CancellationToken cancellation)
    {
        var scope = source is null ? null : inspector.Inspect(source);
        var receipts = await context.SourceSmokeReceipts.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.StartedUtc).ThenByDescending(r => r.Id).Take(200).ToListAsync(cancellation);
        if (await context.SourceSmokeReceipts.AnyAsync(r => r.ProjectId == projectId && !r.CleanupConfirmed, cancellation))
        {
            blockers.Add("SOURCE_SMOKE_CLEANUP_PENDING");
        }

        return [.. receipts.Select(r => new DeliverySmoke(r.Id, r.RunId, r.SourceSha256, r.State.ToString(),
            r.Report()?.Status, current && r.IsCurrent(scope), r.CleanupConfirmed))];
    }
}
