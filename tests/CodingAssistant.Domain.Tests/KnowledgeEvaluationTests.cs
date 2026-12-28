using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class KnowledgeEvaluationTests
{
    private static string Key(char source, int offset) => new string(source, 32) + ":" + offset;

    [Fact]
    public void Frozen_corpus_requires_all_supported_languages_and_has_stable_digest()
    {
        var cases = new[]
        {
            Case("python-api", DocumentationLanguage.Python, "3.13", DocumentationAuthority.NormativeReference),
            Case("python-syntax", DocumentationLanguage.Python, "3.13", DocumentationAuthority.NormativeReference),
            Case("csharp-api", DocumentationLanguage.CSharp, "12", DocumentationAuthority.NormativeReference),
            Case("csharp-version", DocumentationLanguage.CSharp, "12", DocumentationAuthority.NormativeReference),
            Case("javascript-api", DocumentationLanguage.JavaScript, "ES2024", DocumentationAuthority.NormativeReference),
            Case("javascript-web", DocumentationLanguage.JavaScript, "ES2024", DocumentationAuthority.ApprovedThirdParty),
            Case("rust-api", DocumentationLanguage.Rust, "1.83.0", DocumentationAuthority.NormativeReference),
            Case("rust-version", DocumentationLanguage.Rust, "1.83.0", DocumentationAuthority.NormativeReference),
            Case("typescript-api", DocumentationLanguage.TypeScript, "5.9", DocumentationAuthority.OfficialGuide),
            Case("typescript-version", DocumentationLanguage.TypeScript, "5.9", DocumentationAuthority.OfficialGuide),
        };
        var corpus = new KnowledgeEvaluationCorpus("rag-language-expert-v1", 1, cases).Require();

        Assert.Equal(corpus.Digest(), new KnowledgeEvaluationCorpus("rag-language-expert-v1", 1,
            [.. cases.Reverse()]).Digest());
        Assert.Equal(10, corpus.Cases.Count);
        Assert.Equal(5, corpus.Cases.Select(subject => subject.Language).Distinct().Count());

        Assert.Throws<DomainException>(() => (cases[0] with { Kind = (KnowledgeEvaluationCaseKind)99 }).Require());

        Assert.Throws<DomainException>(() => new KnowledgeEvaluationCorpus("rag-language-expert-v1", 1,
            cases.Where(subject => subject.CaseId != "python-syntax").ToArray()).Require());
    }

    [Fact]
    public void Retrieval_score_reports_recall_precision_rank_version_authority_and_budget()
    {
        var subject = Case("python-api", DocumentationLanguage.Python, "3.13",
            DocumentationAuthority.NormativeReference) with
        {
            RelevantChunkKeys = [Key('a', 0), Key('b', 40)],
        };
        var score = KnowledgeEvaluationScoring.Score(subject,
        [
            new(Key('a', 0), DocumentationLanguage.Python, "3.13", DocumentationAuthority.NormativeReference, 100),
            new(Key('c', 0), DocumentationLanguage.Python, "3.13", DocumentationAuthority.NormativeReference, 100),
            new(Key('b', 40), DocumentationLanguage.Python, "3.12", DocumentationAuthority.OfficialGuide, 100),
        ], characterBudget: 400);

        Assert.Equal(1d, score.RecallAtK);
        Assert.Equal(2d / 3d, score.PrecisionAtK);
        Assert.Equal(1d, score.MeanReciprocalRank);
        Assert.Equal(1d, score.CitationCoverage);
        Assert.Equal(2d / 3d, score.VersionCorrectness);
        Assert.Equal(2d / 3d, score.AuthorityCorrectness);
        Assert.Equal(1d, score.FrameworkCorrectness);
        Assert.Equal(.75d, score.BudgetUtilization);
    }

    [Fact]
    public void Retrieval_score_exposes_duplicates_and_refuses_unbounded_observations()
    {
        var subject = Case("rust-api", DocumentationLanguage.Rust, "1.83.0",
            DocumentationAuthority.NormativeReference);
        var duplicate = new KnowledgeEvaluationHit(Key('a', 0), DocumentationLanguage.Rust, "1.83.0",
            DocumentationAuthority.NormativeReference, 80);
        var score = KnowledgeEvaluationScoring.Score(subject, [duplicate, duplicate]);
        Assert.Equal(.5d, score.DuplicateRate);
        Assert.Throws<DomainException>(() => KnowledgeEvaluationScoring.Score(subject,
            Enumerable.Repeat(duplicate, KnowledgeRanking.MaximumResults + 1).ToArray()));
    }

    [Fact]
    public void Missing_and_unanswerable_cases_score_an_empty_readback_as_a_correct_refusal()
    {
        var missing = Case("python-missing", DocumentationLanguage.Python, "3.13",
            DocumentationAuthority.NormativeReference) with
        {
            Kind = KnowledgeEvaluationCaseKind.Missing,
            RelevantChunkKeys = [],
        };

        var score = KnowledgeEvaluationScoring.Score(missing, []);

        Assert.Equal(0, score.RelevantCount);
        Assert.Equal(1d, score.RecallAtK);
        Assert.Equal(1d, score.PrecisionAtK);
        Assert.Equal(1d, score.CitationCoverage);
        Assert.Throws<DomainException>(() => (missing with { RelevantChunkKeys = [Key('a', 0)] }).Require());
    }

    [Fact]
    public void React_evaluation_requires_an_exact_framework_and_version_match()
    {
        var subject = Case("javascript-react", DocumentationLanguage.JavaScript, "ES2024",
            DocumentationAuthority.ApprovedThirdParty) with
        {
            Framework = DocumentationFramework.React,
            FrameworkVersion = "19.3.1",
        };

        var matching = new KnowledgeEvaluationHit(subject.RelevantChunkKeys[0], subject.Language, subject.Version,
            subject.Authority, 100, DocumentationFramework.React, "19.3.1");
        var wrongVersion = matching with { FrameworkVersion = "19.2.0" };
        var missingFramework = matching with { Framework = null, FrameworkVersion = null };

        Assert.Equal(1d, KnowledgeEvaluationScoring.Score(subject, [matching]).FrameworkCorrectness);
        Assert.Equal(0d, KnowledgeEvaluationScoring.Score(subject, [wrongVersion]).FrameworkCorrectness);
        Assert.Equal(0d, KnowledgeEvaluationScoring.Score(subject, [missingFramework]).FrameworkCorrectness);
        Assert.Throws<DomainException>(() => (matching with
        {
            Framework = DocumentationFramework.React,
            FrameworkVersion = "18.3.0",
        }).Require());
    }

    [Fact]
    public void TypeScript_evaluation_requires_exact_version_and_official_authority()
    {
        var subject = Case("typescript-api", DocumentationLanguage.TypeScript, "5.9",
            DocumentationAuthority.OfficialGuide);
        var matching = new KnowledgeEvaluationHit(subject.RelevantChunkKeys[0], subject.Language, subject.Version,
            subject.Authority, 100);
        var wrongVersion = matching with { Version = "5.8" };
        var wrongAuthority = matching with { Authority = DocumentationAuthority.ApprovedThirdParty };

        var exact = KnowledgeEvaluationScoring.Score(subject, [matching]);
        Assert.Equal(1d, exact.RecallAtK);
        Assert.Equal(1d, exact.VersionCorrectness);
        Assert.Equal(1d, exact.AuthorityCorrectness);
        Assert.Equal(1d, exact.CitationCoverage);
        Assert.Equal(0d, KnowledgeEvaluationScoring.Score(subject, [wrongVersion]).VersionCorrectness);
        Assert.Equal(0d, KnowledgeEvaluationScoring.Score(subject, [wrongAuthority]).AuthorityCorrectness);
    }

    [Fact]
    public void Report_requires_complete_corpus_scores_and_is_reproducible()
    {
        var corpus = new KnowledgeEvaluationCorpus("rag-language-expert-v1", 1,
            [Case("python-api", DocumentationLanguage.Python, "3.13", DocumentationAuthority.NormativeReference),
             Case("python-syntax", DocumentationLanguage.Python, "3.13", DocumentationAuthority.NormativeReference),
             Case("csharp-api", DocumentationLanguage.CSharp, "12", DocumentationAuthority.NormativeReference),
             Case("csharp-version", DocumentationLanguage.CSharp, "12", DocumentationAuthority.NormativeReference),
             Case("javascript-api", DocumentationLanguage.JavaScript, "ES2024", DocumentationAuthority.NormativeReference),
             Case("javascript-web", DocumentationLanguage.JavaScript, "ES2024", DocumentationAuthority.ApprovedThirdParty),
             Case("rust-api", DocumentationLanguage.Rust, "1.83.0", DocumentationAuthority.NormativeReference),
             Case("rust-version", DocumentationLanguage.Rust, "1.83.0", DocumentationAuthority.NormativeReference),
             Case("typescript-api", DocumentationLanguage.TypeScript, "5.9", DocumentationAuthority.OfficialGuide),
             Case("typescript-version", DocumentationLanguage.TypeScript, "5.9", DocumentationAuthority.OfficialGuide)]).Require();
        var scores = corpus.Cases.Select(subject => KnowledgeEvaluationScoring.Score(subject,
            [new KnowledgeEvaluationHit(subject.RelevantChunkKeys[0], subject.Language, subject.Version,
                subject.Authority, 100)])).ToArray();

        var first = KnowledgeEvaluationReport.Compose(corpus, scores, new string('a', 32),
            new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero));
        var second = KnowledgeEvaluationReport.Compose(corpus, scores, new string('b', 32),
            new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(corpus.Digest(), first.CorpusSha256);
        Assert.Equal(first.Digest(), second.Digest());
        Assert.Throws<DomainException>(() => KnowledgeEvaluationReport.Compose(corpus, scores[..^1],
            new string('c', 32), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Paired_plan_binds_the_frozen_corpus_model_task_budget_and_confirmation()
    {
        var corpus = new KnowledgeEvaluationCorpus("rag-language-expert-v1", 1,
            [Case("python-api", DocumentationLanguage.Python, "3.13", DocumentationAuthority.NormativeReference),
             Case("python-syntax", DocumentationLanguage.Python, "3.13", DocumentationAuthority.NormativeReference),
             Case("csharp-api", DocumentationLanguage.CSharp, "12", DocumentationAuthority.NormativeReference),
             Case("csharp-version", DocumentationLanguage.CSharp, "12", DocumentationAuthority.NormativeReference),
             Case("javascript-api", DocumentationLanguage.JavaScript, "ES2024", DocumentationAuthority.NormativeReference),
             Case("javascript-web", DocumentationLanguage.JavaScript, "ES2024", DocumentationAuthority.ApprovedThirdParty),
             Case("rust-api", DocumentationLanguage.Rust, "1.83.0", DocumentationAuthority.NormativeReference),
             Case("rust-version", DocumentationLanguage.Rust, "1.83.0", DocumentationAuthority.NormativeReference),
             Case("typescript-api", DocumentationLanguage.TypeScript, "5.9", DocumentationAuthority.OfficialGuide),
             Case("typescript-version", DocumentationLanguage.TypeScript, "5.9", DocumentationAuthority.OfficialGuide)]).Require();
        var plan = new KnowledgeEvaluationPairPlan(new string('a', 32), corpus.Digest(), corpus.Revision,
            new string('b', 64), "Answer only from the supplied approved documentation.", 4_000,
            corpus.Cases.Select(subject => subject.CaseId).ToArray()).Require(corpus);

        Assert.StartsWith("APPROVE RAG EVALUATION ", plan.Confirmation());
        Assert.Equal(plan.Digest(), (plan with { PlanId = new string('c', 32) }).Digest());
        Assert.Throws<DomainException>(() => (plan with { CorpusSha256 = new string('d', 64) }).Require(corpus));
        Assert.Throws<DomainException>(() => (plan with { CaseIds = plan.CaseIds.Take(plan.CaseIds.Count - 1).ToArray() }).Require(corpus));
    }

    [Fact]
    public void Trial_readiness_is_explicitly_blocked_even_after_plan_approval()
    {
        var plan = new KnowledgeEvaluationPairPlan(new string('a', 32), new string('b', 64), 1,
            new string('c', 64), "Use only approved documentation.", 4_000,
            Enumerable.Range(0, 8).Select(index => "case-" + index).ToArray());
        var draft = KnowledgeEvaluationTrialReadiness.Assess(plan, approved: false);
        var approved = KnowledgeEvaluationTrialReadiness.Assess(plan, approved: true);

        Assert.Equal(KnowledgeEvaluationTrialReadiness.Blocked, draft.State);
        Assert.Contains(KnowledgeEvaluationTrialReadiness.PlanNotApproved, draft.Reasons);
        Assert.Contains(KnowledgeEvaluationTrialReadiness.TrialRunnerNotImplemented, approved.Reasons);
        Assert.False(approved.TrialAuthorizationGranted);
        Assert.False(approved.GeneratedExecutionAllowed);
        Assert.False(approved.NetworkAccessAllowed);
        Assert.NotEqual(approved.Digest(), (approved with { PlanId = new string('d', 32) }).Digest());
    }

    private static KnowledgeEvaluationCase Case(string id, DocumentationLanguage language, string version,
        DocumentationAuthority authority) => new(id, language, version, authority, "exact language reference",
        [Key('a', 0)]);
}
