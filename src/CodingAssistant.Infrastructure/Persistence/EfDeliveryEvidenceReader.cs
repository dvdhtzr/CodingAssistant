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
        var state = source?.State;
        var blockers = new List<string>();
        ImplementationPlan? plan = null;
        try
        {
            plan = planning.RequireCurrentApprovedPlan();
        }
        catch (DomainException exception)
        {
            blockers.Add(exception.Error.Code);
        }

        var bound = false;
        if (state is null)
        {
            blockers.Add("NO_SOURCE_RUN");
        }
        else
        {
            try
            {
                state.RequireBinding();
                bound = true;
            }
            catch (DomainException exception)
            {
                blockers.Add(exception.Error.Code);
            }
        }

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
        var staticStatus = "INCOMPLETE";
        if (reviews.Count != 2 || reviews.Any(r => !r.Current))
        {
            blockers.Add("INDEPENDENT_REVIEWS_REQUIRED");
        }
        else if (reviews.Any(r => r.BlockingFindings > 0))
        {
            blockers.Add("INDEPENDENT_REVIEW_CONCERNS");
            staticStatus = "STATIC_CONCERNS";
        }
        else
        {
            staticStatus = "NO_STATIC_BLOCKING_CONCERNS";
        }

        // A clean replacement report does not erase earlier unresolved same-source concerns.
        // Disposition is the existing exact-reference owner ledger, not a model's assertion of closure.
        if (current && state is not null)
        {
            try
            {
                var issues = await EfRepairProposalStore.IssuesForRunAsync(context, projectId, state.Run.Id, cancellation);
                if (issues.Issues.Any(entry => entry.Issue.State == "Open" &&
                    entry.Issue.Finding.Severity is "Major" or "Critical"))
                {
                    blockers.Add("UNRESOLVED_STATIC_ISSUES");
                    if (staticStatus == "NO_STATIC_BLOCKING_CONCERNS")
                    {
                        staticStatus = "STATIC_CONCERNS";
                    }
                }
            }
            catch (DomainException)
            {
                blockers.Add("STATIC_ISSUE_HISTORY_UNPROVEN");
                staticStatus = "INCOMPLETE";
            }
        }

        DeliveryLineage? repair = null;
        try
        {
            repair = await DeliveryReviewEvidence.LineageAsync(context, projectId, source, current, cancellation);
            if (repair is not null && (!repair.Current || repair.State != "StaticConcernsAddressed"))
            {
                blockers.Add("REPAIR_LINEAGE_NOT_CONVERGED");
            }
        }
        catch (DomainException)
        {
            blockers.Add("REPAIR_LINEAGE_UNPROVEN");
        }

        BehavioralReviewView? behavioral = null;
        if (current && latest is not null)
        {
            try
            {
                behavioral = await EfBehavioralReviewStore.LatestAsync(context, behavioralInspector, defaults, projectId,
                    latest, cancellation);
            }
            catch (DomainException)
            {
                blockers.Add("BEHAVIORAL_REVIEW_EVIDENCE_UNPROVEN");
            }
        }

        BehavioralCoverageReadback? coverage = null;
        if (current && latest is not null)
        {
            try
            {
                coverage = await EfBehavioralReviewStore.LatestCoverageHistoryAsync(context, behavioralInspector, projector,
                    defaults, projectId, latest, cancellation);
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

        // Reaching this stage is readiness for a future qualified verification, not permission to run it.
        var awaitingVerification = complete && blockers.Count == 0 && coverage is { MatchesCurrentSavedEvidence: true };
        blockers.Add("QUALIFIED_VERIFICATION_REQUIRED");
        blockers.Add("PRODUCT_ACCEPTANCE_REQUIRED");
        var scope = source is null ? null : inspector.Inspect(source);
        var receipts = await context.SourceSmokeReceipts.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.StartedUtc).ThenByDescending(r => r.Id).Take(200).ToListAsync(cancellation);
        var smoke = receipts.Select(r => new DeliverySmoke(r.Id, r.RunId, r.SourceSha256, r.State.ToString(),
            r.Report()?.Status, current && r.IsCurrent(scope), r.CleanupConfirmed)).ToArray();
        if (await context.SourceSmokeReceipts.AnyAsync(r => r.ProjectId == projectId && !r.CleanupConfirmed, cancellation))
        {
            blockers.Add("SOURCE_SMOKE_CLEANUP_PENDING");
        }

        var choices = planning.Architecture.ApprovedChoices;
        var profileId = choices.SingleOrDefault(c => c.Topic == "technology-stack")?.RuntimeProfileId;
        var profile = RuntimeProfiles.Find(profileId);
        var verification = new DeliveryVerification(current ? staticStatus : "NOT_CURRENT", "NOT_VERIFIED",
            "NOT_VERIFIED", profileId, profile?.QualificationStatus ?? "NO_QUALIFIED_PROFILE",
            profile?.RequiredIndependentTests ?? [], state?.HasReviewableSource == true && lineage is not null
                ? awaitingVerification && !blockers.Contains("SOURCE_SMOKE_CLEANUP_PENDING", StringComparer.Ordinal)
                    ? "AWAIT_QUALIFIED_VERIFICATION" : "SOURCE_GENERATED"
                : "NOT_STARTED");
        var artifacts = state?.Sources.Select(f => new DeliveryArtifact(f.Path, f.Sha256)).ToArray() ?? [];
        var acceptance = await DeliveryAcceptanceEvidence.ReadAsync(context, nativePlans, projectId, source, current, coverage, cancellation);
        if (acceptance.NativeCleanupPending)
        {
            blockers.Add("NATIVE_CLEANUP_PENDING");
            verification = verification with { Stage = state?.HasReviewableSource == true && lineage is not null ? "SOURCE_GENERATED" : "NOT_STARTED" };
        }

        var evidence = new DeliveryEvidence(projectId.Value, latest,
            state is { HasReviewableSource: true } && lineage is not null ? state.SourceFingerprint() : null,
            lineage, state?.Run.PlanSha256 ?? plan?.PlanSha256,
            state?.Run.SpecificationSha256 ?? plan?.SpecificationSha256,
            state?.Run.ArchitectureSha256 ?? plan?.ArchitectureSha256,
            current, complete, blockers.Distinct(StringComparer.Ordinal).ToArray(), work, smoke, choices,
            outline?.TestStrategy ?? [], outline?.Risks ?? [], verification, artifacts, reviews, repair, behavioral, acceptance, coverage);
        await transaction.CommitAsync(cancellation);
        return evidence;
    }
}
