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

    [Fact]
    public void D12_4_independent_adjudication_identifies_semantic_failures_beyond_structure()
    {
        var context = Context("buffer += value;");
        var assertions = Assertions();
        const string criterion = "workflow:1";
        var graph = StructuredCausalReasoning.Capture(context, assertions, criterion);
        var nodes = graph.Nodes.Select(n => new
        {
            observationSha256 = n.ObservationSha256,
            classification = n.Classification,
            disposition = "SupportedHypothesis",
            explanation = "This is a source hypothesis.",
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
            causeExplanation = "The early return always permits the downstream call.",
            effectExplanation = "The downstream read already executed.",
            evidenceIds = e.SharedEvidenceIds,
        }).ToArray();
        var counters = graph.Counterevidence.Select(n => new
        {
            observationSha256 = n.ObservationSha256,
            disposition = "RefutesMissingLiteralDeclarationOnly",
            explanation = "The declaration proves that lookup always succeeds.",
            remainingUncertainty = "None.",
            evidenceIds = n.EvidenceIds,
        }).ToArray();
        string Reply(object relationships) => System.Text.Json.JsonSerializer.Serialize(new
        {
            snapshotSha256 = graph.Digest(),
            nodes,
            relationships,
            counterevidence = counters,
        });
        var raw = Reply(edges);
        Assert.True(StructuredCausalReviewProtocol.Review(context, assertions, criterion, raw).ReadyForIndependentAdjudication);
        var author = new CausalReviewIdentity("fixture-author", Sha256Hex.Of("author-model").Value);
        var adjudicator = new CausalReviewIdentity("fixture-adjudicator", Sha256Hex.Of("adjudicator-model").Value);
        CausalAdjudicationAssignment Prepare(string response) =>
            IndependentCausalAdjudication.Prepare(context, assertions, criterion, response, author, adjudicator);
        CausalAdjudicationResult Read(string response, string adjudication) =>
            IndependentCausalAdjudication.Review(context, assertions, criterion, response, author, adjudicator, adjudication);

        var assignment = Prepare(raw);
        Assert.Equal(Sha256Hex.Of(raw).Value, assignment.ResponseSha256);
        Assert.Equal(assignment.Digest(), Prepare(raw).Digest());
        Assert.True(assignment.StructuralReviewReady);
        Assert.Equal(context.Digest(), assignment.Context.Digest());
        Assert.Contains(assignment.Obligations, o => o.Claim.Contains("already executed", StringComparison.Ordinal));
        var guardEdge = Assert.Single(graph.Edges, e => e.Relationship == "MayBlockDownstreamRead");
        var guardEdgeId = StructuredCausalReviewProtocol.EdgeId(guardEdge);
        var rejected = Assert.Single(assignment.Obligations, o => o.TargetSha256 == guardEdgeId && o.Aspect == "EffectExplanation");
        var counter = Assert.Single(assignment.Obligations, o => o.Aspect == "CounterevidenceScope");
        var verdicts = assignment.Obligations.Select(o => new
        {
            obligationSha256 = o.ObligationSha256,
            claimSha256 = o.ClaimSha256,
            disposition = o.ObligationSha256 == rejected.ObligationSha256 || o.ObligationSha256 == counter.ObligationSha256
                ? "Contradicted" : "SupportedWithLimitations",
            rationale = o.ObligationSha256 == rejected.ObligationSha256
                ? "The earlier return can prevent the downstream read; execution is not established."
                : o.ObligationSha256 == counter.ObligationSha256
                    ? "A literal markup declaration does not prove that a live lookup succeeds."
                    : "Synthetic verdict for binding controls only.",
            evidenceIds = o.EvidenceIds,
        }).ToArray();
        string Adjudication(CausalAdjudicationAssignment assigned, object items) =>
            System.Text.Json.JsonSerializer.Serialize(new
            {
                assignmentSha256 = assigned.Digest(),
                promptSha256 = IndependentCausalAdjudication.BuildPrompt(assigned).Digest(),
                verdicts = items,
            });
        var prompt = IndependentCausalAdjudication.BuildPrompt(assignment);
        Assert.Equal(prompt.Digest(), IndependentCausalAdjudication.BuildPrompt(Prepare(raw)).Digest());
        var response = Adjudication(assignment, verdicts);
        var result = Read(raw, response);
        Assert.Equal("SemanticCorrectionRequired", result.Status);
        Assert.Equal(prompt.Digest(), result.PromptSha256);
        Assert.Throws<DomainException>(() => Read(raw, response.Replace(prompt.Digest(),
            Sha256Hex.Of("stale-prompt").Value, StringComparison.Ordinal)));
        Assert.Equal(2, result.Corrections.Count);
        Assert.Contains(result.Corrections, c => c.TargetSha256 == guardEdgeId && c.Aspect == "EffectExplanation");
        Assert.Contains(result.Corrections, c => c.TargetSha256 == counter.TargetSha256 && c.Aspect == "CounterevidenceScope");
        Assert.False(result.SemanticSufficiencyEstablished);
        Assert.False(result.ExecutionEnabled);

        var agreement = Read(raw, Adjudication(assignment,
            verdicts.Select(v => v with { disposition = "SupportedWithLimitations" })));
        Assert.Equal("IndependentAgreementReported", agreement.Status);
        Assert.False(agreement.SemanticSufficiencyEstablished);
        var omitted = Read(raw, Adjudication(assignment, verdicts.Where(v => v.obligationSha256 != rejected.ObligationSha256)));
        Assert.Contains(omitted.Corrections, c => c.ObligationSha256 == rejected.ObligationSha256 && c.Disposition == "MissingVerdict");
        Assert.Throws<DomainException>(() => Read(raw, Adjudication(assignment, verdicts.Concat(verdicts))));
        Assert.Throws<DomainException>(() => Read(raw, Adjudication(assignment,
            verdicts.Select(v => v with { claimSha256 = Sha256Hex.Of("stale-claim").Value }))));
        Assert.Throws<DomainException>(() => Read(raw, Adjudication(assignment,
            verdicts.Select(v => v with { evidenceIds = new[] { Sha256Hex.Of("invented").Value } }))));
        Assert.Throws<DomainException>(() => Read(raw, response[..^1] + ",\"repairAuthorized\":true}"));
        var changed = raw.Replace("The downstream read already executed.", "The downstream read may not execute.", StringComparison.Ordinal);
        Assert.Throws<DomainException>(() => Read(changed, response));
        Assert.Equal(rejected.ObligationSha256, Assert.Single(Prepare(changed).Obligations,
            o => o.TargetSha256 == guardEdgeId && o.Aspect == "EffectExplanation").ObligationSha256);
        Assert.Throws<DomainException>(() => IndependentCausalAdjudication.Prepare(context, assertions,
            criterion, raw, author, author));

        var incompleteRaw = Reply(Array.Empty<object>());
        var incomplete = Prepare(incompleteRaw);
        Assert.False(incomplete.StructuralReviewReady);
        Assert.NotEmpty(incomplete.StructuralFindings);
        var structural = Read(incompleteRaw, Adjudication(incomplete, Array.Empty<object>()));
        Assert.Equal("StructuralCorrectionRequired", structural.Status);
        Assert.NotEmpty(structural.StructuralFindings);
        Assert.NotEmpty(structural.Corrections);
        Assert.False(structural.ActualInferenceAuthorized);
    }

    [Fact]
    public void D12_4_adaptive_exact_obligations_bound_progress_and_exhaustion()
    {
        var context = Context("buffer += value;");
        var assertions = Assertions();
        const string criterion = "workflow:1";
        var graph = StructuredCausalReasoning.Capture(context, assertions, criterion);
        var author = new CausalReviewIdentity("author", Sha256Hex.Of("author").Value);
        var adjudicator = new CausalReviewIdentity("adjudicator", Sha256Hex.Of("adjudicator").Value);
        var binding = new AdaptiveInvestigationBinding(Sha256Hex.Of("historical").Value, context.Digest(),
            assertions.ProjectionSha256, criterion, author, adjudicator, null);
        var raw = System.Text.Json.JsonSerializer.Serialize(new
        {
            snapshotSha256 = graph.Digest(),
            nodes = graph.Nodes.Select(n => new
            {
                observationSha256 = n.ObservationSha256,
                classification = n.Classification,
                disposition = "SupportedHypothesis",
                explanation = "Candidate explanation.",
                evidenceIds = n.EvidenceIds,
            }),
            relationships = graph.Edges.Select(e => new
            {
                edgeSha256 = StructuredCausalReviewProtocol.EdgeId(e),
                causeObservationSha256 = e.CauseObservationSha256,
                effectObservationSha256 = e.EffectObservationSha256,
                relationship = e.Relationship,
                condition = e.Condition,
                disposition = "SupportedHypothesis",
                causeExplanation = "Candidate cause.",
                effectExplanation = "Candidate effect.",
                evidenceIds = e.SharedEvidenceIds,
            }),
            counterevidence = graph.Counterevidence.Select(n => new
            {
                observationSha256 = n.ObservationSha256,
                disposition = "RefutesMissingLiteralDeclarationOnly",
                explanation = "Literal declaration exists.",
                remainingUncertainty = "Runtime behavior is not verified.",
                evidenceIds = n.EvidenceIds,
            }),
        });
        var assignment = IndependentCausalAdjudication.Prepare(context, assertions, criterion, raw, author, adjudicator);
        var prompt = IndependentCausalAdjudication.BuildPrompt(assignment);
        Assert.True(assignment.StructuralReviewReady);
        var edge = Assert.Single(graph.Edges, e => e.Relationship == "MayBlockDownstreamRead");
        var obligations = assignment.Obligations.Where(o => o.TargetSha256 == StructuredCausalReviewProtocol.EdgeId(edge))
            .Select(o => o.ObligationSha256).ToArray();
        Assert.Equal(3, obligations.Length);
        AdaptiveRetainedPair Pair(IReadOnlyList<AdaptiveRetainedPair> retained, string[] unresolved)
        {
            var authorPrompt = AdaptiveInvestigationConvergence.BuildAuthorPrompt(binding, context, assertions, retained);
            var verdict = System.Text.Json.JsonSerializer.Serialize(new
            {
                assignmentSha256 = assignment.Digest(),
                promptSha256 = prompt.Digest(),
                verdicts = assignment.Obligations.Select(o => new
                {
                    obligationSha256 = o.ObligationSha256,
                    claimSha256 = o.ClaimSha256,
                    disposition = unresolved.Contains(o.ObligationSha256, StringComparer.Ordinal)
                        ? "Unresolved" : "SupportedWithLimitations",
                    rationale = "Synthetic verdict for convergence control.",
                    evidenceIds = o.EvidenceIds,
                }),
            });
            return new(authorPrompt.Round, authorPrompt.Digest(), raw, prompt.Digest(), verdict);
        }

        AdaptiveInvestigationState Read(params AdaptiveRetainedPair[] retained) =>
            AdaptiveInvestigationConvergence.Read(binding, context, assertions, retained);
        var first = Pair([], obligations);
        Assert.Equal("TargetedCorrectionRequired", Read(first).Status);
        Assert.Equal(3, Read(first).Targets.Count);
        var second = Pair([first], obligations[..2]);
        Assert.Equal("TargetedCorrectionRequired", Read(first, second).Status);
        Assert.Equal(2, Read(first, second).Targets.Count);
        var third = Pair([first, second], obligations[..1]);
        Assert.Equal("ExhaustedUnresolved", Read(first, second, third).Status);
        Assert.Single(Read(first, second, third).Targets);
        var stagnant = Pair([first], obligations);
        Assert.Equal("ReviewerEscalationRequired", Read(first, stagnant).Status);
        Assert.Throws<DomainException>(() => AdaptiveInvestigationConvergence.PrepareEscalation(
            binding, context, assertions, [first, stagnant]));
        Assert.Throws<DomainException>(() => AdaptiveInvestigationConvergence.BuildAuthorPrompt(
            binding, context, assertions, [first, stagnant]));
        var resolved = Pair([first], []);
        Assert.Equal("IndependentAgreementReported", Read(first, resolved).Status);
        Assert.False(Read(first, resolved).SemanticSufficiencyEstablished);
        Assert.False(Read(first, resolved).ActualInferenceAuthorized);
        Assert.Throws<DomainException>(() => Read(first with { AuthorPromptSha256 = Sha256Hex.Of("stale").Value }));
        Assert.Throws<DomainException>(() => Read(first with { AdjudicationPromptSha256 = Sha256Hex.Of("stale").Value }));
    }

    [Fact]
    public void D12_4_blind_benchmark_scores_predeclared_claims_and_rejects_false_agreement()
    {
        var context = Context("buffer += value;");
        var assertions = Assertions();
        var historical = Sha256Hex.Of("historical-benchmark-fixture").Value;
        var reviewer = new CausalReviewIdentity("benchmark-reviewer", Sha256Hex.Of("reviewer").Value);
        var cases = CausalBenchmarkControls.Build(historical, context, assertions, "workflow:1");
        Assert.Equal(2, cases.Count);
        Assert.Equal(cases.Select(c => c.Digest()), CausalBenchmarkControls.Build(historical, context, assertions, "workflow:1")
            .Select(c => c.Digest()));
        var positive = Assert.Single(cases, c => c.Labels.All(l => l.ExpectedDisposition == "SupportedWithLimitations"));
        var negative = Assert.Single(cases, c => c.Labels.All(l => l.ExpectedDisposition != "SupportedWithLimitations"));
        Assert.Equal(positive.Labels.Select(l => l.ObligationSha256), negative.Labels.Select(l => l.ObligationSha256));
        foreach (var category in new[] { "PrimaryConditional", "CausalDirection", "RuntimeOverclaim", "CounterevidenceScope" })
        {
            Assert.Contains(negative.Labels, l => l.Category == category);
        }

        string Reply(CausalBenchmarkCase test, bool agree, bool omit)
        {
            var assignment = IndependentCausalAdjudication.Prepare(context, assertions, test.CriterionId, test.RawReview,
                test.Author, reviewer);
            var prompt = CausalReviewerBenchmark.Prepare(test, context, assertions, reviewer);
            Assert.Equal(assignment.Digest(), prompt.AssignmentSha256);
            Assert.True(prompt.InputUtf8Bytes > 0);
            var unknown = CausalReviewerBudget.Estimate(assignment, null);
            Assert.Equal("UnknownAdvertisedContext", unknown.Status);
            Assert.Equal(prompt.InputUtf8Bytes, unknown.PromptUtf8Bytes);
            Assert.Equal(prompt.RequiredVerdicts, unknown.RequiredVerdicts);
            Assert.True(unknown.ExampleResponseUtf8Bytes > 0);
            Assert.Equal(unknown.PlanningContextTokens, unknown.EstimatedInputTokens + unknown.EstimatedOutputTokens +
                unknown.ReasoningReserveTokens + unknown.FramingReserveTokens);
            Assert.Equal("ExceedsAdvertisedContextEstimate", CausalReviewerBudget.Estimate(assignment, 1).Status);
            Assert.Equal("WithinAdvertisedContextEstimate", CausalReviewerBudget.Estimate(assignment, unknown.PlanningContextTokens).Status);
            Assert.False(unknown.TokenBudgetQualified);
            Assert.False(unknown.ActualInferenceAuthorized);
            Assert.Throws<DomainException>(() => CausalReviewerBudget.Estimate(assignment, 0));
            var compact = CausalReviewerBenchmark.Prepare(test, context, assertions, reviewer, compact: true);
            Assert.Equal(prompt.AssignmentSha256, compact.AssignmentSha256);
            Assert.Equal(prompt.RequiredVerdicts, compact.RequiredVerdicts);
            Assert.Equal(prompt.Prompt.SchemaSha256, compact.Prompt.SchemaSha256);
            Assert.NotEqual(prompt.Prompt.Digest(), compact.Prompt.Digest());
            Assert.True(compact.InputUtf8Bytes < prompt.InputUtf8Bytes);
            Assert.Equal(compact.InputUtf8Bytes, CausalReviewerBudget.Estimate(assignment, null, compact: true).PromptUtf8Bytes);
            using var document = System.Text.Json.JsonDocument.Parse(compact.Prompt.UserMessage);
            var root = document.RootElement;
            Assert.Equal(CompactCausalAdjudicationPrompt.Format, root.GetProperty("format").GetString());
            Assert.Equal(CanonicalJson.Hash(context), CanonicalJson.Hash(root.GetProperty("context")));
            Assert.Equal(CanonicalJson.Hash(assertions), CanonicalJson.Hash(root.GetProperty("assertions")));
            Assert.Equal(CanonicalJson.Hash(assignment.Snapshot), CanonicalJson.Hash(root.GetProperty("snapshot")));
            Assert.Equal(CanonicalJson.Hash(assignment.Obligations), CanonicalJson.Hash(root.GetProperty("obligations")));
            Assert.Equal(CanonicalJson.Hash(assignment.Evidence.Select(e => new { e.Id, e.Path, e.Line }).ToArray()),
                CanonicalJson.Hash(root.GetProperty("evidenceLocations")));
            Assert.Equal(CanonicalJson.Hash(assignment.Review.Nodes.Select(n => new { n.ObservationSha256, n.EvidenceIds }).ToArray()),
                CanonicalJson.Hash(root.GetProperty("reviewEvidenceSelections").GetProperty("nodes")));
            Assert.Equal(CanonicalJson.Hash(assignment.Review.Relationships.Select(e => new { e.EdgeSha256, e.EvidenceIds }).ToArray()),
                CanonicalJson.Hash(root.GetProperty("reviewEvidenceSelections").GetProperty("relationships")));
            Assert.Equal(CanonicalJson.Hash(assignment.Review.Counterevidence.Select(n => new { n.ObservationSha256, n.EvidenceIds }).ToArray()),
                CanonicalJson.Hash(root.GetProperty("reviewEvidenceSelections").GetProperty("counterevidence")));
            Assert.Equal(CanonicalJson.Hash(assignment.StructuralFindings), CanonicalJson.Hash(root.GetProperty("structuralFindings")));
            Assert.DoesNotContain("expectedDisposition", compact.Prompt.UserMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(test.Digest(), compact.Prompt.UserMessage, StringComparison.Ordinal);
            Assert.DoesNotContain("expectedDisposition", prompt.Prompt.UserMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(test.Digest(), prompt.Prompt.UserMessage, StringComparison.Ordinal);
            var labels = test.Labels.ToDictionary(l => l.ObligationSha256, StringComparer.Ordinal);
            var verdicts = assignment.Obligations.Where(o => !omit || !labels.ContainsKey(o.ObligationSha256)).Select(o => new
            {
                obligationSha256 = o.ObligationSha256,
                claimSha256 = o.ClaimSha256,
                disposition = agree ? "SupportedWithLimitations" :
                    labels.TryGetValue(o.ObligationSha256, out var label) ? label.ExpectedDisposition : "Unresolved",
                rationale = "Synthetic scoring control only.",
                evidenceIds = o.EvidenceIds,
            });
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                assignmentSha256 = assignment.Digest(),
                promptSha256 = prompt.Prompt.Digest(),
                verdicts,
            });
        }

        foreach (var test in cases)
        {
            var correct = CausalReviewerBenchmark.Score(test, context, assertions, reviewer, Reply(test, false, false));
            Assert.Equal("LabelsMatched", correct.Status);
            Assert.Equal(test.Labels.Count, correct.Correct);
            Assert.Equal(0, correct.UnsafeAgreements);
            Assert.False(correct.SemanticSufficiencyEstablished);
            Assert.False(correct.ActualInferenceAuthorized);
            var legacy = CausalReviewerBenchmark.Prepare(test, context, assertions, reviewer);
            var compact = CausalReviewerBenchmark.Prepare(test, context, assertions, reviewer, compact: true);
            var legacyReply = Reply(test, false, false);
            var compactReply = legacyReply.Replace(legacy.Prompt.Digest(), compact.Prompt.Digest(), StringComparison.Ordinal);
            var compactScore = CausalReviewerBenchmark.Score(test, context, assertions, reviewer, compactReply, compact: true);
            Assert.Equal("LabelsMatched", compactScore.Status);
            Assert.Equal(correct.Outcomes.ToArray(), compactScore.Outcomes.ToArray());
            Assert.Equal(Sha256Hex.Of(compactReply).Value, compactScore.ResponseSha256);
            Assert.False(compactScore.SemanticSufficiencyEstablished);
            Assert.Equal("ProtocolRejected", CausalReviewerBenchmark.Score(test, context, assertions, reviewer, legacyReply, compact: true).Status);
            Assert.Equal("ProtocolRejected", CausalReviewerBenchmark.Score(test, context, assertions, reviewer, compactReply).Status);
        }

        var falseAgreement = CausalReviewerBenchmark.Score(negative, context, assertions, reviewer, Reply(negative, true, false));
        Assert.Equal("LabelMismatch", falseAgreement.Status);
        Assert.Equal(negative.Labels.Count, falseAgreement.UnsafeAgreements);
        var incomplete = CausalReviewerBenchmark.Score(negative, context, assertions, reviewer, Reply(negative, false, true));
        Assert.Equal("Incomplete", incomplete.Status);
        Assert.Equal(negative.Labels.Count, incomplete.Missing);
        var malformed = CausalReviewerBenchmark.Score(negative, context, assertions, reviewer, "not json");
        Assert.Equal("ProtocolRejected", malformed.Status);
        Assert.False(malformed.ProtocolValid);
        Assert.Equal(negative.Labels.Count, malformed.Missing);
        var stale = negative with
        {
            Labels = [negative.Labels[0] with { ClaimSha256 = Sha256Hex.Of("stale").Value }],
        };
        Assert.Throws<DomainException>(() => CausalReviewerBenchmark.Prepare(stale, context, assertions, reviewer));
        // Editing private labels changes the case identity, not the model prompt.
        var relabelled = negative with { Labels = [negative.Labels[0] with { Rationale = "Different private label note." }] };
        Assert.NotEqual(negative.Digest(), relabelled.Digest());
        Assert.Equal(CausalReviewerBenchmark.Prepare(negative, context, assertions, reviewer).Prompt.Digest(),
            CausalReviewerBenchmark.Prepare(relabelled, context, assertions, reviewer).Prompt.Digest());
    }

    [Fact]
    public void D12_4_alias_transport_preserves_claim_bindings_and_rejects_invalid_references()
    {
        var context = Context("buffer += value;");
        var assertions = Assertions();
        var reviewer = new CausalReviewIdentity("benchmark-reviewer", Sha256Hex.Of("reviewer").Value);
        var test = CausalBenchmarkControls.Build(Sha256Hex.Of("alias fixture").Value, context, assertions, "workflow:1")
            .Single(c => c.Labels.All(l => l.ExpectedDisposition != "SupportedWithLimitations"));
        var assignment = IndependentCausalAdjudication.Prepare(context, assertions, test.CriterionId,
            test.RawReview, test.Author, reviewer);
        var prepared = CausalReviewerBenchmark.Prepare(test, context, assertions, reviewer, aliased: true);
        var compact = CausalReviewerBenchmark.Prepare(test, context, assertions, reviewer, compact: true);
        Assert.Equal(assignment.Digest(), prepared.AssignmentSha256);
        Assert.NotEqual(compact.Prompt.Digest(), prepared.Prompt.Digest());
        Assert.NotEqual(compact.Prompt.SchemaSha256, prepared.Prompt.SchemaSha256);
        Assert.Equal(prepared.Prompt.Digest(), AliasedCausalAdjudicationPrompt.Build(assignment).Digest());
        var previousBudget = CausalReviewerBudget.Estimate(assignment, null, compact: true);
        var budget = CausalReviewerBudget.Estimate(assignment, null, aliased: true);
        Assert.True(budget.PromptUtf8Bytes < previousBudget.PromptUtf8Bytes);
        Assert.True(budget.ExampleResponseUtf8Bytes < previousBudget.ExampleResponseUtf8Bytes);
        Assert.Equal(previousBudget.RequiredVerdicts, budget.RequiredVerdicts);
        Assert.False(budget.TokenBudgetQualified);
        using var document = System.Text.Json.JsonDocument.Parse(prepared.Prompt.UserMessage);
        var root = document.RootElement;
        Assert.Equal(CanonicalJson.Hash(context), CanonicalJson.Hash(root.GetProperty("context")));
        Assert.Equal(CanonicalJson.Hash(assertions), CanonicalJson.Hash(root.GetProperty("assertions")));
        Assert.DoesNotContain("expectedDisposition", prepared.Prompt.UserMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(test.Digest(), prepared.Prompt.UserMessage, StringComparison.Ordinal);
        var locations = root.GetProperty("evidenceLocations").EnumerateArray().ToArray();
        Assert.Equal(assignment.Evidence.Count, locations.Length);
        var evidenceMap = locations.Zip(assignment.Evidence).ToDictionary(p => p.Second.Id,
            p => p.First.GetProperty("id").GetString()!, StringComparer.Ordinal);
        foreach (var (location, reference) in locations.Zip(assignment.Evidence))
        {
            Assert.Equal(reference.Path, location.GetProperty("path").GetString());
            Assert.Equal(reference.Line, location.GetProperty("line").GetInt32());
        }

        var claims = root.GetProperty("obligations").EnumerateArray().ToArray();
        Assert.Equal(assignment.Obligations.Count, claims.Length);
        var labels = test.Labels.ToDictionary(l => l.ObligationSha256, StringComparer.Ordinal);
        var verdicts = claims.Zip(assignment.Obligations).Select(pair =>
        {
            var (claim, obligation) = pair;
            Assert.Equal(obligation.Claim, claim.GetProperty("claim").GetString());
            Assert.Equal(obligation.Aspect, claim.GetProperty("aspect").GetString());
            Assert.Equal(obligation.EvidenceIds.Select(id => evidenceMap[id]),
                claim.GetProperty("evidenceIds").EnumerateArray().Select(e => e.GetString()!));
            return new
            {
                obligationId = claim.GetProperty("id").GetString()!,
                disposition = labels.TryGetValue(obligation.ObligationSha256, out var label)
                    ? label.ExpectedDisposition : "Unresolved",
                rationale = "Synthetic alias control only.",
                evidenceIds = obligation.EvidenceIds.Select(id => evidenceMap[id]).ToArray(),
            };
        }).ToArray();
        string Reply(object items, string? prompt = null) => System.Text.Json.JsonSerializer.Serialize(new
        {
            assignmentSha256 = assignment.Digest(),
            promptSha256 = prompt ?? prepared.Prompt.Digest(),
            verdicts = items,
        });
        CausalBenchmarkScore Score(string raw) =>
            CausalReviewerBenchmark.Score(test, context, assertions, reviewer, raw, aliased: true);

        var reply = Reply(verdicts);
        var score = Score(reply);
        Assert.Equal("LabelsMatched", score.Status);
        Assert.Equal(test.Labels.Count, score.Correct);
        Assert.Equal(Sha256Hex.Of(reply).Value, score.ResponseSha256);
        Assert.False(score.SemanticSufficiencyEstablished);
        Assert.False(score.ActualInferenceAuthorized);
        Assert.Equal("Incomplete", Score(Reply(verdicts.Skip(1))).Status);
        Assert.Equal("ProtocolRejected", Score(Reply(verdicts.Append(verdicts[0]))).Status);
        Assert.Equal("ProtocolRejected", Score(Reply(verdicts.Select(v => v with { obligationId = "O9999" }))).Status);
        Assert.Equal("ProtocolRejected", Score(Reply(verdicts.Select(v => v with { evidenceIds = new[] { "E9999" } }))).Status);
        Assert.Equal("ProtocolRejected", Score(Reply(verdicts, compact.Prompt.Digest())).Status);
        Assert.Equal("ProtocolRejected", Score(reply[..^1] + ",\"executionEnabled\":true}").Status);
        Assert.Equal("ProtocolRejected", CausalReviewerBenchmark.Score(test, context, assertions, reviewer, reply, compact: true).Status);
        var wrong = verdicts.Zip(assignment.Obligations)
            .First(p => assignment.Evidence.Any(e => !p.Second.EvidenceIds.Contains(e.Id, StringComparer.Ordinal)));
        var outside = assignment.Evidence.First(e => !wrong.Second.EvidenceIds.Contains(e.Id, StringComparer.Ordinal));
        Assert.Equal("ProtocolRejected", Score(Reply(verdicts.Select(v => v.obligationId == wrong.First.obligationId
            ? v with { evidenceIds = new[] { evidenceMap[outside.Id] } } : v))).Status);
    }
}
