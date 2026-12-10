using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.CodeAtlas.Tests;

public sealed class StructuredCausalReasoningTests
{
    private static InvestigationSourceContext File(string path, string content) =>
        new(path, Sha256Hex.Of(content).Value, content);

    private static InvestigationEvidenceContext Context(string transition) =>
        new(Sha256Hex.Of("structured fixture").Value,
            [new("workflow:1", "workflow", "Failed", "Activate, then finish.")],
            [File("main.js", $$"""
                let stage = '';
                let buffer = '';
                function route(value) {
                    if (value === 'Finish') {
                        finish();
                        return;
                    }
                    {{transition}}
                }
                function finish() {
                    if (stage === '') {
                        return;
                    }
                    switch (stage) {
                        case 'Activate':
                            break;
                    }
                    stage = '';
                    save();
                }
                function save() {
                    const item = `${stage}`;
                }
                const present = document.getElementById('status');
                """),
             File("page.html", """
                <output id="status"></output>
                <button aria-label="Activate">Activate</button>
                <button aria-label="Finish">Finish</button>
                <script src="main.js"></script>
                """)]);

    private static BehavioralAssertionProjection Assertions() =>
        new("fixture", Sha256Hex.Of("fixture evaluator").Value,
            [new("workflow", 1, 5,
                [new(new("ClickExactButton", "p", "Activate"), 2),
                 new(new("ClickExactButton", "p", "Finish"), 3)],
                [])]);

    [Fact]
    public void D12_4_structured_causal_projection_distinguishes_guard_and_conditional_read()
    {
        var source = Context("buffer += value;");
        var graph = StructuredCausalReasoning.Capture(source, Assertions(), "workflow:1");
        Assert.Equal(graph.Digest(), StructuredCausalReasoning.Capture(source, Assertions(), "workflow:1").Digest());
        var transition = Assert.Single(graph.Nodes, n => n.Kind == "RequiredSwitchCaseWithoutLiteralTransitionObserved");
        var guard = Assert.Single(graph.Nodes, n => n.Kind == "GuardWithOnlyEmptyDirectWritesObserved");
        var downstream = Assert.Single(graph.Nodes, n => n.Kind == "GuardPrecedesDownstreamReadCandidate");
        var reset = Assert.Single(graph.Nodes, n => n.Kind == "EmptyWriteBeforeCallAndTemplateRead");
        Assert.Equal("PrimaryDefectCandidate", transition.Classification);
        Assert.Equal("ConditionalDefectCandidate", downstream.Classification);
        Assert.Equal("ConditionalDefectCandidate", reset.Classification);
        Assert.Contains(graph.Edges, e => e.CauseObservationSha256 == transition.ObservationSha256 &&
            e.EffectObservationSha256 == guard.ObservationSha256 && e.Relationship == "MayLeaveGuardStateEmpty");
        Assert.Contains(graph.Edges, e => e.CauseObservationSha256 == guard.ObservationSha256 &&
            e.EffectObservationSha256 == downstream.ObservationSha256 && e.Relationship == "MayBlockDownstreamRead");
        Assert.All(graph.Edges, e => Assert.False(string.IsNullOrWhiteSpace(e.Condition)));
        Assert.Contains(graph.Counterevidence, n => n.Subject == "status" &&
            n.Classification == "LiteralDeclarationCounterevidence");
        Assert.False(graph.SemanticSufficiencyEstablished);
        Assert.False(graph.ExecutionEnabled);
        var control = StructuredCausalReasoning.Capture(Context("stage = 'Activate';"), Assertions(), "workflow:1");
        Assert.DoesNotContain(control.Nodes, n => n.Kind == "GuardWithOnlyEmptyDirectWritesObserved");
        Assert.DoesNotContain(control.Edges, e => e.Relationship == "MayBlockDownstreamRead");
        Assert.Throws<DomainException>(() => StructuredCausalReasoning.Capture(source, Assertions(), "unknown"));
    }

    [Fact]
    public void D12_4_adaptive_planning_requires_semantic_findings_and_detects_stagnation()
    {
        var graph = StructuredCausalReasoning.Capture(Context("buffer += value;"), Assertions(), "workflow:1");
        var guard = Assert.Single(graph.Nodes, n => n.Kind == "GuardWithOnlyEmptyDirectWritesObserved");
        var counter = Assert.Single(graph.Counterevidence, n => n.Subject == "status");
        var a = new CausalSemanticFinding(guard.ObservationSha256, "MissingCondition",
            "The guard depends on state supplied by a prior action.", guard.EvidenceIds);
        var b = new CausalSemanticFinding(counter.ObservationSha256, "UnresolvedCounterevidence",
            "Literal declaration refutes a missing declaration, not all runtime lookup failures.", counter.EvidenceIds);
        CausalSemanticReviewRound Round(int number, params CausalSemanticFinding[] findings) =>
            new(graph.Digest(), number, findings);
        var first = Round(1, a, b);
        var correction = AdaptiveCausalInvestigation.Plan(graph, [first]);
        Assert.Equal("TargetedCorrectionRequired", correction.Status);
        Assert.Equal(2, correction.NextRound);
        Assert.Equal(2, correction.Targets.Count);
        Assert.False(correction.ActualInferenceAuthorized);
        var stagnant = Round(2, a with { Rationale = "Reworded explanation." }, b);
        Assert.Equal("ReviewerEscalationRequired", AdaptiveCausalInvestigation.Plan(graph, [first, stagnant]).Status);
        Assert.Throws<DomainException>(() => AdaptiveCausalInvestigation.Plan(graph, [first, stagnant, Round(3, a)]));
        var second = Round(2, a);
        Assert.Equal("TargetedCorrectionRequired", AdaptiveCausalInvestigation.Plan(graph, [first, second]).Status);
        Assert.Equal("ExhaustedUnresolved", AdaptiveCausalInvestigation.Plan(graph, [first, second, Round(3, a)]).Status);
        var empty = AdaptiveCausalInvestigation.Plan(graph, [first, Round(2)]);
        Assert.Equal("IndependentAdjudicationRequired", empty.Status);
        Assert.False(empty.SemanticSufficiencyEstablished);
        Assert.Throws<DomainException>(() => AdaptiveCausalInvestigation.Plan(graph, [Round(1, a with { Rationale = "" })]));
        Assert.Throws<DomainException>(() => AdaptiveCausalInvestigation.Plan(graph,
            [Round(1, a with { EvidenceIds = [Sha256Hex.Of("invented").Value] })]));
        Assert.Throws<DomainException>(() => AdaptiveCausalInvestigation.Plan(graph,
            [first with { SnapshotSha256 = Sha256Hex.Of("stale").Value }]));
    }

    [Fact]
    public void D12_4_structured_review_requires_directed_explanations_and_counterevidence_scope()
    {
        var context = Context("buffer += value;");
        var assertions = Assertions();
        var graph = StructuredCausalReasoning.Capture(context, assertions, "workflow:1");
        var nodes = graph.Nodes.Select(n => new
        {
            observationSha256 = n.ObservationSha256,
            classification = n.Classification,
            disposition = "SupportedHypothesis",
            explanation = "A lexical observation supports a candidate, not a verified runtime result.",
            evidenceIds = n.EvidenceIds,
        }).ToArray();
        var edges = graph.Edges.Select(e => new
        {
            edgeSha256 = StructuredCausalReviewProtocol.EdgeId(e),
            causeObservationSha256 = e.CauseObservationSha256,
            effectObservationSha256 = e.EffectObservationSha256,
            relationship = e.Relationship,
            condition = e.Condition,
            disposition = "SupportedHypothesis",
            causeExplanation = "The preceding state may prevent further processing.",
            effectExplanation = "The downstream operation depends on the stated condition.",
            evidenceIds = e.SharedEvidenceIds,
        }).ToArray();
        var counters = graph.Counterevidence.Select(n => new
        {
            observationSha256 = n.ObservationSha256,
            disposition = "RefutesMissingLiteralDeclarationOnly",
            explanation = "A matching declaration exists in the linked markup.",
            remainingUncertainty = "A live lookup has not been verified.",
            evidenceIds = n.EvidenceIds,
        }).ToArray();
        string Reply(object observations, object relationships, object counterevidence) =>
            System.Text.Json.JsonSerializer.Serialize(new
            {
                snapshotSha256 = graph.Digest(),
                nodes = observations,
                relationships,
                counterevidence,
            });
        StructuredCausalReviewCheck Check(string response) =>
            StructuredCausalReviewProtocol.Review(context, assertions, "workflow:1", response);

        var valid = Reply(nodes, edges, counters);
        var check = Check(valid);
        Assert.True(check.StructuredCoverageComplete);
        Assert.True(check.ReadyForIndependentAdjudication);
        Assert.False(check.SemanticSufficiencyEstablished);
        Assert.False(check.ActualInferenceAuthorized);
        Assert.False(check.ExecutionEnabled);
        Assert.Equal(Sha256Hex.Of(valid).Value, StructuredCausalReviewProtocol.Parse(graph, valid).ResponseSha256);

        var omitted = Check(Reply(nodes, Array.Empty<object>(), Array.Empty<object>()));
        Assert.False(omitted.StructuredCoverageComplete);
        Assert.Contains(omitted.Findings, f => f.Issue == "MissingEffect");
        Assert.Contains(omitted.Findings, f => f.Issue == "UnresolvedCounterevidence");
        var wrong = Check(Reply(nodes.Select(n => n.classification == "ConditionalDefectCandidate"
            ? n with { classification = "PrimaryDefectCandidate" } : n), edges, counters));
        Assert.Contains(wrong.Findings, f => f.Issue == "IncorrectClassification");
        var unconditional = Check(Reply(nodes, edges.Select(e => e with { condition = "Always executes." }), counters));
        Assert.Contains(unconditional.Findings, f => f.Issue == "MissingCondition");
        var unresolved = Check(Reply(nodes, edges, counters.Select(c => c with { disposition = "UnresolvedApplicability" })));
        Assert.False(unresolved.ReadyForIndependentAdjudication);
        Assert.Contains(unresolved.Findings, f => f.Issue == "UnresolvedCounterevidence");
        Assert.Throws<DomainException>(() => Check(Reply(nodes, edges.Select(e => e with
        {
            causeObservationSha256 = e.effectObservationSha256,
            effectObservationSha256 = e.causeObservationSha256,
        }), counters)));
        Assert.Throws<DomainException>(() => Check(Reply(nodes, edges,
            counters.Select(c => c with { disposition = "RuntimeLookupVerified" }))));
        Assert.Throws<DomainException>(() => Check(Reply(nodes.Select(n => n with { explanation = "" }), edges, counters)));
        Assert.Throws<DomainException>(() => Check(Reply(nodes.Concat(nodes), edges, counters)));
        Assert.Throws<DomainException>(() => Check(valid[..^1] + ",\"executionEnabled\":true}"));
        Assert.Throws<DomainException>(() => Check(valid.Replace(graph.Digest(), Sha256Hex.Of("stale").Value, StringComparison.Ordinal)));
        Assert.Throws<DomainException>(() => Check(Reply(nodes.Select(n => n with
        {
            evidenceIds = new[] { Sha256Hex.Of("invented").Value },
        }), edges, counters)));
        Assert.Throws<DomainException>(() => Check("{\"decision\":\"ReviewCandidates\",\"selectedIds\":[],\"consideredCounterevidenceIds\":[]}"));
    }
}
