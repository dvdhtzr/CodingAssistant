using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.CodeAtlas;

// Separate successor projection: never change D12.3 observation identities,
// selection results, criterion classifications or historical receipt bindings.
public sealed record CausalReasoningNode(string ObservationSha256, string Kind,
    string Subject, string Classification, IReadOnlyList<string> EvidenceIds);

public sealed record CausalReasoningEdge(string CauseObservationSha256,
    string EffectObservationSha256, string Relationship, string Condition,
    IReadOnlyList<string> SharedEvidenceIds);

public sealed record CausalReasoningSnapshot(string ContextSha256, string CatalogSha256,
    string AssertionProjectionSha256, string CriterionId,
    IReadOnlyList<CausalReasoningNode> Nodes, IReadOnlyList<CausalReasoningEdge> Edges,
    IReadOnlyList<CausalReasoningNode> Counterevidence)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
    public bool SemanticSufficiencyEstablished => false;
    public bool FunctionalVerification => false;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

// Conservative candidate relationships, not a complete control-flow proof.
// Shared source lines are necessary but not sufficient to establish causality.
public static class StructuredCausalReasoning
{
    public static CausalReasoningSnapshot Capture(InvestigationEvidenceContext context,
        BehavioralAssertionProjection assertions, string criterionId)
    {
        if (!context.FailedCriteria.Any(c => c.CriterionId == criterionId))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var catalog = CausalEvidenceCatalog.Capture(context);
        var observations = CausalInvestigationProjection.Project(context, catalog, assertions);
        var candidates = observations.Where(o => o.CriterionId == criterionId).ToArray();
        var counter = observations.Where(o => o.Kind == "LiteralDomIdCounterevidence").ToArray();
        if (candidates.Length > 128 || counter.Length > 128)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var edges = new List<CausalReasoningEdge>();
        void Relate(CausalObservation cause, CausalObservation effect, string relationship, string condition)
        {
            var shared = cause.EvidenceIds.Intersect(effect.EvidenceIds, StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToArray();
            if (shared.Length >= 2)
            {
                edges.Add(new(cause.Digest(), effect.Digest(), relationship, condition,
                    Array.AsReadOnly(shared)));
            }
        }

        foreach (var guard in candidates.Where(o => o.Kind == "GuardWithOnlyEmptyDirectWritesObserved"))
        {
            foreach (var transition in candidates.Where(o =>
                o.Kind == "RequiredSwitchCaseWithoutLiteralTransitionObserved" &&
                o.Subject.StartsWith(guard.Subject + ":", StringComparison.Ordinal)))
            {
                Relate(transition, guard, "MayLeaveGuardStateEmpty", "If no other reachable write supplies the required state");
            }

            foreach (var downstream in candidates.Where(o =>
                o.Kind == "GuardPrecedesDownstreamReadCandidate" && o.Subject == guard.Subject))
            {
                Relate(guard, downstream, "MayBlockDownstreamRead", "The downstream read is conditional on passing the guard");
            }
        }

        foreach (var downstream in candidates.Where(o => o.Kind == "GuardPrecedesDownstreamReadCandidate"))
        {
            foreach (var reset in candidates.Where(o =>
                o.Kind == "EmptyWriteBeforeCallAndTemplateRead" && o.Subject == downstream.Subject))
            {
                Relate(downstream, reset, "ConditionalDownstreamStateLoss",
                    "Only if the guard is passed and the reset precedes the relevant read");
            }
        }

        var orderedEdges = edges.DistinctBy(e => (e.CauseObservationSha256, e.EffectObservationSha256, e.Relationship))
            .OrderBy(e => e.CauseObservationSha256, StringComparer.Ordinal)
            .ThenBy(e => e.EffectObservationSha256, StringComparer.Ordinal)
            .ThenBy(e => e.Relationship, StringComparer.Ordinal).ToArray();
        string Classify(CausalObservation observation)
        {
            var id = observation.Digest();
            return observation.Kind switch
            {
                "LiteralDomIdCounterevidence" => "LiteralDeclarationCounterevidence",
                "RequiredSwitchCaseWithoutLiteralTransitionObserved" or
                    "GuardWithOnlyEmptyDirectWritesObserved" => "PrimaryDefectCandidate",
                "GuardPrecedesDownstreamReadCandidate" => "ConditionalDefectCandidate",
                "EmptyWriteBeforeCallAndTemplateRead" when orderedEdges.Any(e =>
                    e.EffectObservationSha256 == id && e.Relationship == "ConditionalDownstreamStateLoss")
                    => "ConditionalDefectCandidate",
                "EmptyWriteBeforeCallAndTemplateRead" or "NegativeSentinelBeforeNonnegativeGuard"
                    => "IndependentDefectCandidate",
                _ => "SupportingObservation",
            };
        }

        CausalReasoningNode Node(CausalObservation o) =>
            new(o.Digest(), o.Kind, o.Subject, Classify(o), Array.AsReadOnly(o.EvidenceIds.ToArray()));

        return new(context.Digest(), catalog.Digest(), assertions.ProjectionSha256, criterionId,
            Array.AsReadOnly(candidates.Select(Node).OrderBy(n => n.ObservationSha256, StringComparer.Ordinal).ToArray()),
            Array.AsReadOnly(orderedEdges),
            Array.AsReadOnly(counter.Select(Node).OrderBy(n => n.ObservationSha256, StringComparer.Ordinal).ToArray()));
    }
}

// This is an offline plan, not a commission or an authorization. An
// independent adjudicator supplies evidence-bound findings; a finding ID
// alone or a model's self-assessment cannot establish semantic sufficiency.
public sealed record CausalSemanticFinding(string TargetSha256, string Issue,
    string Rationale, IReadOnlyList<string> EvidenceIds);

public sealed record CausalSemanticReviewRound(string SnapshotSha256, int Round,
    IReadOnlyList<CausalSemanticFinding> Findings);

public sealed record CausalCorrectionPlan(string Status, int NextRound,
    IReadOnlyList<CausalSemanticFinding> Targets)
{
    public bool ActualInferenceAuthorized => false;
    public bool SemanticSufficiencyEstablished => false;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

public static class AdaptiveCausalInvestigation
{
    public const int MaximumRounds = 3;

    // Call only with independently obtained semantic findings. No trust or
    // authentication of the adjudicator is asserted by this pure planner.
    // Empty findings route to adjudication, not automatic acceptance.
    public static CausalCorrectionPlan Plan(CausalReasoningSnapshot snapshot,
        IReadOnlyList<CausalSemanticReviewRound> rounds)
    {
        if (rounds.Count is < 1 or > MaximumRounds)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var targets = snapshot.Nodes.Concat(snapshot.Counterevidence)
            .ToDictionary(n => n.ObservationSha256, StringComparer.Ordinal);
        var digest = snapshot.Digest();
        foreach (var (round, index) in rounds.Select((r, i) => (r, i)))
        {
            if (round.Round != index + 1 || round.SnapshotSha256 != digest ||
                round.Findings.Count > 128 ||
                round.Findings.DistinctBy(f => (f.TargetSha256, f.Issue)).Count() != round.Findings.Count ||
                (index < rounds.Count - 1 && round.Findings.Count == 0))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            foreach (var finding in round.Findings)
            {
                if (!targets.TryGetValue(finding.TargetSha256, out var target) ||
                    finding.Issue is not ("UnsupportedCause" or "MissingCondition" or "UnresolvedCounterevidence" or
                        "IncorrectClassification" or "MissingEffect" or "InsufficientTrace") ||
                    string.IsNullOrWhiteSpace(finding.Rationale) || finding.Rationale.Length > 2048 ||
                    finding.EvidenceIds.Count is < 1 or > 128 ||
                    finding.EvidenceIds.Distinct(StringComparer.Ordinal).Count() != finding.EvidenceIds.Count ||
                    finding.EvidenceIds.Any(id => !target.EvidenceIds.Contains(id, StringComparer.Ordinal)))
                {
                    throw new DomainException(ErrorCode.InvalidInput);
                }
            }

            if (index > 0 && index < rounds.Count - 1 &&
                (round.Findings.Count == 0 || !Progress(rounds[index - 1], round)))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        var last = rounds[^1];
        var ordered = Array.AsReadOnly(last.Findings.OrderBy(f => f.TargetSha256, StringComparer.Ordinal)
            .ThenBy(f => f.Issue, StringComparer.Ordinal).ToArray());
        if (ordered.Count == 0)
        {
            return new("IndependentAdjudicationRequired", 0, ordered);
        }

        if (last.Round == MaximumRounds)
        {
            return new("ExhaustedUnresolved", 0, ordered);
        }

        if (rounds.Count > 1 && !Progress(rounds[^2], last))
        {
            return new("ReviewerEscalationRequired", 0, ordered);
        }

        return new("TargetedCorrectionRequired", last.Round + 1, ordered);
    }

    // Rewording a rationale is not progress. Require a strict reduction in
    // unresolved obligations without introducing different unresolved issues.
    private static bool Progress(CausalSemanticReviewRound previous, CausalSemanticReviewRound current)
    {
        var before = previous.Findings.Select(f => (f.TargetSha256, f.Issue)).ToHashSet();
        var after = current.Findings.Select(f => (f.TargetSha256, f.Issue)).ToHashSet();
        return after.IsProperSubsetOf(before);
    }
}
