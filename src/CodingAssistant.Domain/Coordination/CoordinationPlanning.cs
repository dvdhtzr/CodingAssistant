using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Domain.Coordination;

public enum CoordinationPlanningDisposition
{
    Ready,
    WaitingForOwner,
    Completed,
    Blocked,
}

/// <summary>Exact input to one ordinary proposal operation. Contains identities only;
/// the existing application service loads its original project, transcript and planning context.</summary>
public sealed record CoordinationPlanningInput(CoordinationOperation Operation, int InterviewSequence,
    int SpecificationVersion, string? SpecificationSha256, string? Topic, int ExpectedRevision,
    string? ArchitectureSha256, string Model, string ModelDigest, string PredecessorSha256)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record CoordinationPlanningSelection(CoordinationPlanningDisposition Disposition,
    string Reason, CoordinationPlanningInput? Input = null);

/// <summary>Pure selection from saved domain artifacts and exact receipts. Never starts a job,
/// approves a proposal, or treats a manually-created replacement as a coordinated result.
/// The persistence adapter must reconstruct the same input in its admission/commit transaction.</summary>
public static class CoordinationPlanning
{
    private const string Technology = "technology-stack";
    private const string Architecture = "architecture-style";

    public static CoordinationBaseline CaptureBaseline(Project project, Interview interview, PlanningState planning,
        string? runId)
    {
        RequireScope(project, interview, planning);
        var tech = planning.Latest(Technology);
        var arch = planning.Latest(Architecture);
        var spec = interview.LatestSpecification;
        var plan = planning.LatestPlan;
        return new CoordinationBaseline(project.Revision, Sha256Hex.Of(project.Objective).Value,
            interview.LastSequence, spec is null ? null : new(spec.Version, spec.Sha256),
            tech?.Revision ?? 0, arch?.Revision ?? 0,
            Choice(tech), Choice(arch), planning.Architecture.Sha256,
            plan is null ? null : new(plan.Revision, plan.PlanSha256), runId,
            tech?.ProposalSha256, arch?.ProposalSha256);
    }

    public static CoordinationPlanningSelection Select(CoordinationGrant grant,
        IReadOnlyList<CoordinationIntent> history, Project project, Interview interview, PlanningState planning,
        string? currentRunId, DateTimeOffset now)
    {
        var approved = grant.RequireApproved(grant.Revision, grant.BindingSha256, now);
        if (approved.Phase != CoordinationPhase.Planning || grant.ProjectId != project.Id)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        CoordinationHistory.RequireNoPending(grant, history);
        var baseline = approved.Baseline;
        var current = CaptureBaseline(project, interview, planning, currentRunId);
        var spec = interview.LatestSpecification;
        var tech = planning.Latest(Technology);
        var arch = planning.Latest(Architecture);
        var plan = planning.LatestPlan;
        if (current.ProjectRevision != baseline.ProjectRevision || current.ObjectiveSha256 != baseline.ObjectiveSha256 ||
            current.InterviewSequence < baseline.InterviewSequence || current.RunId != baseline.RunId ||
            !Matches(baseline.Specification, current.Specification, Receipt(CoordinationOperation.DraftSpecification)) ||
            !Matches(Artifact(baseline.TechnologyRevision, baseline.TechnologyProposalSha256 ?? baseline.TechnologyChoice?.ProposalSha256),
                Artifact(current.TechnologyRevision, current.TechnologyProposalSha256), Receipt(CoordinationOperation.RecommendTechnologyStack)) ||
            !Matches(Artifact(baseline.ArchitectureRevision, baseline.ArchitectureProposalSha256 ?? baseline.ArchitectureChoice?.ProposalSha256),
                Artifact(current.ArchitectureRevision, current.ArchitectureProposalSha256), Receipt(CoordinationOperation.RecommendArchitectureStyle)) ||
            !Matches(baseline.Plan, current.Plan, Receipt(CoordinationOperation.DraftPlan)) ||
            (baseline.TechnologyChoice is { } bc && bc != current.TechnologyChoice) ||
            (baseline.ArchitectureChoice is { } ba && ba != current.ArchitectureChoice) ||
            (baseline.ArchitectureSha256 is not null && baseline.ArchitectureSha256 != current.ArchitectureSha256))
        {
            return Blocked("ScopeOrArtifactChanged");
        }

        // No implicit regeneration, deferred-decision replacement or stale-plan refresh.
        if (spec is { IsActive: false } ||
            (tech is not null && (!planning.IsCurrent(tech) || tech.Status is ArchitectureDecisionStatus.Deferred or ArchitectureDecisionStatus.Superseded)) ||
            (arch is not null && (!planning.IsCurrent(arch) || arch.Status is ArchitectureDecisionStatus.Deferred or ArchitectureDecisionStatus.Superseded)) ||
            (plan is not null && (!planning.IsCurrent(plan) || plan.Status == ImplementationPlanStatus.Superseded)))
        {
            return Blocked("HistoricalOrDeferredArtifact");
        }

        var po = approved.Models.Single(m => m.Role == AgentRole.ProductOwner);
        if (interview.Session is { } session && session.Model != po.Name)
        {
            return Blocked("InterviewModelChanged");
        }

        var predecessor = CanonicalJson.Hash(new
        {
            schemaVersion = 1,
            grantSha256 = grant.BindingSha256,
            current,
            specificationStatus = spec?.Status,
            technologyStatus = tech?.Status,
            architectureStatus = arch?.Status,
            planStatus = plan?.Status,
            readyForSpecification = interview.Session?.ReadyForSpecification ?? false,
            ownerAnswers = interview.OwnerAnswers,
            receipts = history.OrderBy(i => i.Operation).Select(i => new { i.BindingSha256, i.ResultSha256 }).ToArray(),
        }).Value;

        if (spec is null)
        {
            return interview.Session is { ReadyForSpecification: true } && interview.OwnerAnswers > 0
                ? Ready(CoordinationOperation.DraftSpecification, null, 0)
                : Waiting("ProductOwnerAnswers");
        }

        if (spec.Status != SpecificationStatus.Approved)
        {
            return Waiting("ApproveSpecification");
        }

        if (tech is null)
        {
            return Ready(CoordinationOperation.RecommendTechnologyStack, Technology, 0);
        }

        if (tech.Status != ArchitectureDecisionStatus.Approved)
        {
            return Waiting("ApproveTechnologyStack");
        }

        if (arch is null)
        {
            return Ready(CoordinationOperation.RecommendArchitectureStyle, Architecture, 0);
        }

        if (arch.Status != ArchitectureDecisionStatus.Approved)
        {
            return Waiting("ApproveArchitectureStyle");
        }

        if (!planning.Architecture.Ready)
        {
            return Blocked("ArchitectureNotCurrent");
        }

        if (plan is null)
        {
            return Ready(CoordinationOperation.DraftPlan, null, 0);
        }

        return plan.Status == ImplementationPlanStatus.Approved
            ? new(CoordinationPlanningDisposition.Completed, "ApprovedPlan")
            : Waiting("ApprovePlan");

        CoordinationIntent? Receipt(CoordinationOperation operation) => history.SingleOrDefault(i => i.Operation == operation);

        CoordinationPlanningSelection Ready(CoordinationOperation operation, string? topic, int expectedRevision)
        {
            var pin = approved.Models.Single(m => m.Role == CoordinationOperations.Role(operation));
            return new(CoordinationPlanningDisposition.Ready, "PrepareProposal", new(operation, interview.LastSequence,
                spec?.Version ?? 0, spec?.Sha256, topic, expectedRevision, planning.Architecture.Sha256,
                pin.Name, pin.Digest, predecessor));
        }
    }

    private static CoordinationArtifact? Artifact(int revision, string? hash) =>
        revision == 0 && hash is null ? null :
        new(revision, hash ?? throw new DomainException(ErrorCode.DelegationNotAuthorized));

    private static bool Matches(CoordinationArtifact? baseline, CoordinationArtifact? current, CoordinationIntent? receipt)
    {
        if (receipt is null)
        {
            return baseline == current;
        }

        // EF4 v1 only prepares a missing artifact, not a newer revision.
        return baseline is null && current is { Revision: 1 } && current.Sha256 == receipt.ResultSha256;
    }

    private static CoordinationChoice? Choice(ArchitectureDecision? decision) =>
        decision is { Status: ArchitectureDecisionStatus.Approved, SelectedOptionId: { } id }
            ? new(decision.Revision, decision.ProposalSha256, id) : null;

    private static CoordinationPlanningSelection Waiting(string reason) => new(CoordinationPlanningDisposition.WaitingForOwner, reason);

    private static CoordinationPlanningSelection Blocked(string reason) => new(CoordinationPlanningDisposition.Blocked, reason);

    private static void RequireScope(Project project, Interview interview, PlanningState planning)
    {
        if (project.Id != interview.ProjectId || project.Id != planning.ProjectId ||
            interview.LatestSpecification?.Version != planning.Specification?.Version ||
            interview.LatestSpecification?.Sha256 != planning.Specification?.Sha256 ||
            interview.LatestSpecification?.Status != planning.Specification?.Status)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }
}
