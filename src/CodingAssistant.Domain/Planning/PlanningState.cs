using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Planning;

/// <summary>An owner-supplied or model-recommended proposal for one topic.</summary>
public sealed record ArchitectureProposal(
    string? Topic,
    int ExpectedRevision,
    int SpecificationVersion,
    string? SpecificationSha256,
    string? RecommendedOptionId,
    string? Rationale,
    IReadOnlyList<ArchitectureOption>? Options);

/// <summary>
/// A project's architecture decisions and implementation plans, checked against the latest
/// specification (v1 <c>ArchitectureDecisionStore</c>, <c>DraftArchitecturePolicy</c> and
/// <c>ImplementationPlanStore</c>). Every change names the revision it expects, and every approval
/// names the exact hash. The store loads this state and the specification in one transaction,
/// applies a change, and saves <see cref="Added"/> with tracked modifications.
/// </summary>
public sealed class PlanningState
{
    private readonly List<ArchitectureDecision> _decisions;
    private readonly List<ImplementationPlan> _plans;
    private readonly List<object> _added = [];

    public PlanningState(ProjectId projectId, Specification? latestSpecification, IEnumerable<ArchitectureDecision> decisions,
        IEnumerable<ImplementationPlan> plans)
    {
        ProjectId = projectId;
        Specification = latestSpecification;
        _decisions = [.. decisions.OrderBy(d => d.Topic, StringComparer.Ordinal).ThenBy(d => d.Revision)];
        _plans = [.. plans.OrderBy(p => p.Revision)];
    }

    public ProjectId ProjectId { get; }

    /// <summary>The latest specification version, approved or not.</summary>
    public Specification? Specification { get; }

    public IReadOnlyList<ImplementationPlan> Plans => _plans;

    public ImplementationPlan? LatestPlan => _plans.LastOrDefault();

    /// <summary>New entities created by the last change, for the store to insert.</summary>
    public IReadOnlyList<object> Added => _added;

    /// <summary>The latest revision of each topic, ordered by topic.</summary>
    public IReadOnlyList<ArchitectureDecision> LatestDecisions =>
        [.. _decisions.GroupBy(d => d.Topic).Select(g => g.Last())];

    public ArchitectureBinding Architecture => ArchitectureBinding.Resolve(ProjectId, Specification, LatestDecisions);

    public IReadOnlyList<ArchitectureDecision> History(string topic) => [.. _decisions.Where(d => d.Topic == topic)];

    public ArchitectureDecision? Latest(string topic) => _decisions.LastOrDefault(d => d.Topic == topic);

    /// <summary>Whether a decision was made for the current approved specification (else STALE_SPECIFICATION).</summary>
    public bool IsCurrent(ArchitectureDecision decision) =>
        Specification is { Status: SpecificationStatus.Approved } s &&
        s.Version == decision.SpecificationVersion && s.Sha256 == decision.SpecificationSha256;

    /// <summary>Whether a plan is bound to the current specification and architecture (else STALE_APPROVALS).</summary>
    public bool IsCurrent(ImplementationPlan plan) =>
        Architecture is { Ready: true } binding && binding.Sha256 == plan.ArchitectureSha256 &&
        Specification!.Version == plan.SpecificationVersion && Specification.Sha256 == plan.SpecificationSha256;

    /// <summary>Checks that the caller's view of the specification is the current approved one.</summary>
    public Specification RequireApprovedSpecification(int version, string? sha256)
    {
        if (version < 1 || !Sha256Hex.IsValid(sha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var specification = Specification is { Status: SpecificationStatus.Approved } approved
            ? approved
            : throw new DomainException(ErrorCode.SpecificationNotApproved);
        return specification.Version == version && specification.Sha256 == sha256
            ? specification
            : throw new DomainException(ErrorCode.SpecificationConflict);
    }

    /// <summary>Checks the caller's expected revision for a topic before a model is asked.</summary>
    public void RequireDecisionRevision(string topic, int expectedRevision)
    {
        if ((Latest(topic)?.Revision ?? 0) != expectedRevision)
        {
            throw new DomainException(ErrorCode.StaleDecision);
        }
    }

    /// <summary>Saves a new revision for a topic, superseding the previous one.</summary>
    public ArchitectureDecision ProposeDecision(ArchitectureProposal proposal, ErrorCode contentError, DateTimeOffset now)
    {
        var topic = ArchitectureDecision.IsTopicId(proposal.Topic) && proposal.ExpectedRevision >= 0
            ? proposal.Topic!
            : throw new DomainException(ErrorCode.InvalidInput);
        var (recommended, rationale, options) = ArchitectureDecision.ValidateProposal(proposal.RecommendedOptionId,
            proposal.Rationale, proposal.Options, contentError);
        var specification = RequireApprovedSpecification(proposal.SpecificationVersion, proposal.SpecificationSha256);
        RequireDecisionRevision(topic, proposal.ExpectedRevision);

        if (Latest(topic) is { Status: not ArchitectureDecisionStatus.Superseded } previous)
        {
            previous.Supersede();
        }

        var decision = ArchitectureDecision.Propose(ProjectId, topic, proposal.ExpectedRevision + 1, specification.Version,
            specification.Sha256, recommended, rationale, options, now);
        _decisions.Add(decision);
        _added.Add(decision);
        return decision;
    }

    /// <summary>Approves or defers the latest proposal for a topic. The confirmation is the exact phrase.</summary>
    public ArchitectureDecision ReviewDecision(string topic, int expectedRevision, string? proposalSha256, string? action,
        string? selectedOptionId, string? confirmation, DateTimeOffset now)
    {
        var approve = action switch
        {
            "Approve" => true,
            "Defer" => false,
            _ => throw new DomainException(ErrorCode.InvalidInput),
        };
        if (!ArchitectureDecision.IsTopicId(topic) || expectedRevision < 1 || !Sha256Hex.IsValid(proposalSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (confirmation != (approve ? "APPROVE " : "DEFER ") + proposalSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var latest = Latest(topic) ?? throw new DomainException(ErrorCode.NotFound);
        if (latest.Revision != expectedRevision || latest.ProposalSha256 != proposalSha256 ||
            latest.Status != ArchitectureDecisionStatus.Proposed)
        {
            throw new DomainException(ErrorCode.StaleDecision);
        }

        _ = RequireApprovedSpecification(latest.SpecificationVersion, latest.SpecificationSha256);
        latest.Review(approve, selectedOptionId, now);
        return latest;
    }

    /// <summary>Checks that the caller's specification and architecture are current before a model is asked.</summary>
    public ArchitectureBinding RequireBinding(int specificationVersion, string? specificationSha256, string? architectureSha256)
    {
        if (!Sha256Hex.IsValid(architectureSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = RequireApprovedSpecification(specificationVersion, specificationSha256);
        var binding = Architecture;
        return binding.Ready && binding.Sha256 == architectureSha256
            ? binding
            : throw new DomainException(ErrorCode.ArchitectureConflict);
    }

    public void RequirePlanRevision(int expectedRevision)
    {
        if (expectedRevision < 0 || (LatestPlan?.Revision ?? 0) != expectedRevision)
        {
            throw new DomainException(expectedRevision < 0 ? ErrorCode.InvalidInput : ErrorCode.StaleImplementationPlan);
        }
    }

    /// <summary>Saves a new plan revision bound to the current approvals, superseding the previous one.</summary>
    public ImplementationPlan ProposePlan(int expectedRevision, int specificationVersion, string? specificationSha256,
        string? architectureSha256, string model, ImplementationOutline outline, DateTimeOffset now)
    {
        var binding = RequireBinding(specificationVersion, specificationSha256, architectureSha256);
        RequirePlanRevision(expectedRevision);
        if (LatestPlan is { Status: not ImplementationPlanStatus.Superseded } previous)
        {
            previous.Supersede();
        }

        var plan = ImplementationPlan.Propose(ProjectId, expectedRevision + 1, specificationVersion, specificationSha256!,
            binding.Sha256!, model, outline, now);
        _plans.Add(plan);
        _added.Add(plan);
        return plan;
    }

    /// <summary>Approves the exact latest proposed plan while its approvals are still current.</summary>
    public ImplementationPlan ApprovePlan(int expectedRevision, string? planSha256, string? confirmation, DateTimeOffset now)
    {
        if (expectedRevision < 1 || !Sha256Hex.IsValid(planSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (confirmation != "APPROVE " + planSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var plan = LatestPlan ?? throw new DomainException(ErrorCode.NotFound);
        if (plan.Revision != expectedRevision || plan.PlanSha256 != planSha256 || plan.Status != ImplementationPlanStatus.Proposed)
        {
            throw new DomainException(ErrorCode.StaleImplementationPlan);
        }

        _ = RequireBinding(plan.SpecificationVersion, plan.SpecificationSha256, plan.ArchitectureSha256);
        plan.Approve(now);
        return plan;
    }

    /// <summary>The approved plan that later work must follow (v1 <c>RequireCurrentApproved</c>).</summary>
    public ImplementationPlan RequireCurrentApprovedPlan()
    {
        var plan = LatestPlan is { Status: ImplementationPlanStatus.Approved } approved
            ? approved
            : throw new DomainException(ErrorCode.PlanNotApproved);
        _ = RequireBinding(plan.SpecificationVersion, plan.SpecificationSha256, plan.ArchitectureSha256);
        return plan;
    }
}
