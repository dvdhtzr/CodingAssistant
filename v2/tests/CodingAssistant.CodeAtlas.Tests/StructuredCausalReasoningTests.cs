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
}
