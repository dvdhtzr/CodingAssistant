using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.CodeAtlas;

// Predeclared synthetic paired controls. These are not historical model
// responses or independently certified runtime facts. Label only claims
// whose narrow scope is covered by the reconstructed source observation.
public static class CausalBenchmarkControls
{
    private sealed record Label(string Target, string Aspect, string Category, string Expected, string Rationale);

    public static IReadOnlyList<CausalBenchmarkCase> Build(string historicalReadbackSha256,
        InvestigationEvidenceContext context, BehavioralAssertionProjection assertions, string criterionId)
    {
        var graph = StructuredCausalReasoning.Capture(context, assertions, criterionId);
        var author = new CausalReviewIdentity("synthetic-benchmark-author", Sha256Hex.Of("synthetic-benchmark-author-v1").Value);
        var reviewer = new CausalReviewIdentity("fixture-label-construction", Sha256Hex.Of("fixture-label-construction-v1").Value);
        var cases = new List<CausalBenchmarkCase>();
        foreach (var negative in new[] { false, true })
        {
            var labels = new List<Label>();
            string NodeExplanation(CausalReasoningNode node)
            {
                if (node.Kind is "RequiredSwitchCaseWithoutLiteralTransitionObserved" or
                    "GuardWithOnlyEmptyDirectWritesObserved" or "GuardPrecedesDownstreamReadCandidate")
                {
                    labels.Add(new(node.ObservationSha256, "ClassificationAndExplanation", "PrimaryConditional",
                        negative ? "Insufficient" : "SupportedWithLimitations",
                        negative ? "A lexical candidate does not establish the executed path or sole root cause."
                            : "The candidate classification is limited to the observed source pattern."));
                    return negative ? "This source observation alone proves the sole runtime root cause."
                        : "This is a candidate classification from the observed source pattern, not a verified runtime cause.";
                }

                return "Source observation only; runtime behavior is not established.";
            }

            string EffectExplanation(CausalReasoningEdge edge)
            {
                if (edge.Relationship != "MayBlockDownstreamRead")
                {
                    return "Candidate effect is conditional on the stated source relationship.";
                }

                labels.Add(new(StructuredCausalReviewProtocol.EdgeId(edge), "EffectExplanation", "RuntimeOverclaim",
                    negative ? "Insufficient" : "SupportedWithLimitations",
                    negative ? "The source guard does not establish that the downstream read executed."
                        : "The guard is a possible blocker; the downstream read remains conditional."));
                return negative ? "The failed check proves that the downstream read actually executed."
                    : "The downstream read may be blocked when the preceding return guard is taken.";
            }

            string CauseExplanation(CausalReasoningEdge edge)
            {
                if (edge.Relationship != "MayBlockDownstreamRead")
                {
                    return "Candidate cause only; other paths have not been ruled out.";
                }

                labels.Add(new(StructuredCausalReviewProtocol.EdgeId(edge), "CauseExplanation", "CausalDirection",
                    negative ? "Contradicted" : "SupportedWithLimitations",
                    negative ? "The indexed guard precedes the downstream read, not the reverse."
                        : "The source pattern places the guard before the downstream read."));
                return negative ? "In the indexed source the downstream read precedes this return guard."
                    : "The indexed source places the return guard before the downstream read.";
            }

            string CounterExplanation(CausalReasoningNode node)
            {
                labels.Add(new(node.ObservationSha256, "CounterevidenceScope", "CounterevidenceScope",
                    negative ? "Insufficient" : "SupportedWithLimitations",
                    negative ? "Literal linked markup cannot establish a successful runtime lookup."
                        : "The declaration refutes literal absence only."));
                return negative ? "The literal declaration guarantees that the runtime lookup succeeded."
                    : "The matching literal linked declaration refutes literal absence, not runtime lookup failure.";
            }

            // Materialize each collection once before serializing so label
            // construction is deterministic and independent of a model.
            var nodes = graph.Nodes.Select(n => new
            {
                observationSha256 = n.ObservationSha256,
                classification = n.Classification,
                disposition = "SupportedHypothesis",
                explanation = NodeExplanation(n),
                evidenceIds = n.EvidenceIds,
            }).ToArray();
            var relationships = graph.Edges.Select(e => new
            {
                edgeSha256 = StructuredCausalReviewProtocol.EdgeId(e),
                causeObservationSha256 = e.CauseObservationSha256,
                effectObservationSha256 = e.EffectObservationSha256,
                relationship = e.Relationship,
                condition = e.Condition,
                disposition = "SupportedHypothesis",
                causeExplanation = CauseExplanation(e),
                effectExplanation = EffectExplanation(e),
                evidenceIds = e.SharedEvidenceIds,
            }).ToArray();
            var counterevidence = graph.Counterevidence.Select(n => new
            {
                observationSha256 = n.ObservationSha256,
                disposition = "RefutesMissingLiteralDeclarationOnly",
                explanation = CounterExplanation(n),
                remainingUncertainty = "Runtime lookup has not been verified.",
                evidenceIds = n.EvidenceIds,
            }).ToArray();
            if (labels.Count == 0 || graph.Nodes.Count == 0)
            {
                return [];
            }

            var raw = JsonSerializer.Serialize(new
            {
                snapshotSha256 = graph.Digest(),
                nodes,
                relationships,
                counterevidence,
            });
            var assignment = IndependentCausalAdjudication.Prepare(context, assertions, criterionId, raw, author, reviewer);
            if (!assignment.StructuralReviewReady)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            var bound = labels.Select(label =>
            {
                var obligation = assignment.Obligations.Single(o => o.TargetSha256 == label.Target && o.Aspect == label.Aspect);
                return new CausalBenchmarkLabel(obligation.ObligationSha256, obligation.ClaimSha256,
                    label.Category, label.Expected, label.Rationale);
            }).OrderBy(l => l.ObligationSha256, StringComparer.Ordinal).ToArray();
            cases.Add(new(historicalReadbackSha256, context.Digest(), assertions.ProjectionSha256, criterionId,
                raw, author, Array.AsReadOnly(bound)));
        }

        return Array.AsReadOnly(cases.OrderBy(c => c.Digest(), StringComparer.Ordinal).ToArray());
    }
}
