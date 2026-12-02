using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Planning;

/// <summary>One owner-approved choice, copied from the exact approved decision revision.</summary>
public sealed record ArchitectureChoice(
    string Topic,
    int Revision,
    string ProposalSha256,
    string SelectedOptionId,
    string Label,
    string Benefit,
    string Tradeoff,
    string? RuntimeProfileId);

public enum ArchitectureReadinessStatus
{
    /// <summary>Both topics are approved for the current approved specification.</summary>
    Ready,

    /// <summary>At least one decision exists, but a topic is missing, unreviewed, deferred or stale.</summary>
    Incomplete,

    /// <summary>No decision has been proposed yet (v1 <c>LEGACY_UNBOUND</c>).</summary>
    NoDecisions,

    /// <summary>The latest specification is not approved.</summary>
    SpecificationNotApproved,
}

/// <summary>
/// The planning-only snapshot of both owner-approved decisions for the exact approved specification
/// (v1 <c>DraftArchitecturePolicy</c>). Its hash binds plans and later work to those decisions.
/// It is never a runtime or execution authorization.
/// </summary>
public sealed record ArchitectureBinding(
    ArchitectureReadinessStatus Status,
    string? Sha256,
    IReadOnlyList<string> BlockingTopics,
    IReadOnlyList<ArchitectureChoice> ApprovedChoices)
{
    public const int SchemaVersion = 1;

    public bool Ready => Status == ArchitectureReadinessStatus.Ready;

    /// <summary>Resolves readiness from the latest specification and the latest revision of each topic.</summary>
    public static ArchitectureBinding Resolve(ProjectId projectId, Specification? specification,
        IReadOnlyList<ArchitectureDecision> latestDecisions)
    {
        if (specification is not { Status: SpecificationStatus.Approved })
        {
            return new(ArchitectureReadinessStatus.SpecificationNotApproved, null, ArchitectureDecision.Topics, []);
        }

        var blocking = new List<string>();
        var choices = new List<ArchitectureChoice>();
        foreach (var topic in ArchitectureDecision.Topics)
        {
            var decision = latestDecisions.SingleOrDefault(d => d.Topic == topic);
            if (decision is not { Status: ArchitectureDecisionStatus.Approved, SelectedOption: { } selected } ||
                decision.SpecificationVersion != specification.Version || decision.SpecificationSha256 != specification.Sha256)
            {
                blocking.Add(topic);
                continue;
            }

            choices.Add(new ArchitectureChoice(topic, decision.Revision, decision.ProposalSha256, selected.Id, selected.Label,
                selected.Benefit, selected.Tradeoff, selected.RuntimeProfileId));
        }

        if (blocking.Count != 0)
        {
            var status = latestDecisions.Count == 0 ? ArchitectureReadinessStatus.NoDecisions : ArchitectureReadinessStatus.Incomplete;
            return new(status, null, blocking, []);
        }

        var hash = CanonicalJson.Hash(new
        {
            schemaVersion = SchemaVersion,
            projectId = projectId.Value,
            specificationVersion = specification.Version,
            specificationSha256 = specification.Sha256,
            choices,
        });
        return new(ArchitectureReadinessStatus.Ready, hash.Value, [], choices);
    }
}
