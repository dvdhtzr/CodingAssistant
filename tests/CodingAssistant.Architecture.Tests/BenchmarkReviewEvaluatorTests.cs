using CodingAssistant.Application.Benchmark;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Architecture.Tests;

/// <summary>
/// The trusted judge for the review and diagnosis criteria, against the cases it actually has to judge.
/// Each criterion is exercised by a submission that should pass and by one that should not, because a
/// judge that has only ever said yes has not been tested.
/// </summary>
public sealed class BenchmarkReviewEvaluatorTests
{
    private static string Folder => Path.Combine(Repository.Root, "benchmarks", "aei1");

    private static BenchmarkCaseExpectations Rules(string caseId) =>
        BenchmarkReviewEvaluator.Read(File.ReadAllText(Path.Combine(Folder, "expectations", caseId + ".json")));

    private static IReadOnlyList<(string FileName, string Text)> Artifact(string name) =>
        [.. new DirectoryInfo(Path.Combine(Folder, "fixtures", name)).GetFiles()
            .Select(file => (file.Name, File.ReadAllText(file.FullName)))];

    private static string Digest(string name) =>
        BenchmarkCohortFile.Artifact([.. Artifact(name).Select(file => (file.FileName, file.Text))]);

    private static BenchmarkReviewSubmission Submission(string caseId, string artifact,
        IReadOnlyList<BenchmarkFinding>? findings = null,
        IReadOnlyList<BenchmarkClaimVerdict>? verdicts = null) =>
        new(caseId, Digest(artifact), findings ?? [], verdicts ?? []);

    private static BenchmarkOutcome Outcome(IReadOnlyList<BenchmarkCriterionJudgement> judged, string criterion) =>
        Assert.Single(judged, entry => entry.CriterionId == criterion).Outcome;

    [Fact]
    public void Every_review_criterion_the_cohort_names_has_a_rule_sealed_with_its_case()
    {
        var cohort = BenchmarkCohortFile.Read(File.ReadAllText(Path.Combine(Folder, "cohort.json")));
        var named = cohort.Cases
            .SelectMany(entry => entry.Criteria.Select(criterion => (entry.CaseId, criterion.CriterionId,
                criterion.VerifierId)))
            .Where(entry => entry.VerifierId == BenchmarkReviewEvaluator.EvaluatorId)
            .ToArray();

        Assert.Equal(5, named.Length);
        Assert.All(named, entry =>
        {
            var rules = Rules(entry.CaseId);
            Assert.Equal(BenchmarkReviewEvaluator.EvaluatorId, rules.EvaluatorId);
            Assert.Contains(entry.CriterionId, rules.Criteria.Keys);
        });

        // And no case seals a rule for a criterion that does not name this evaluator.
        Assert.All(new[] { "Q1", "Q2", "R3" }, caseId => Assert.All(Rules(caseId).Criteria.Keys, criterion =>
            Assert.Contains(named, entry => entry.CaseId == caseId && entry.CriterionId == criterion)));
    }

    [Fact]
    public void The_review_case_passes_on_the_defect_it_was_sealed_with_and_fails_without_it()
    {
        var rules = Rules("Q1");
        var found = Submission("Q1", "notes-regression", [new BenchmarkFinding("notes.js", "total")]);

        Assert.Equal(BenchmarkOutcome.Pass,
            Outcome(BenchmarkReviewEvaluator.Judge(rules, found, Artifact("notes-regression")), "finds-known"));

        // A review that reports nothing has found nothing, however carefully it says so.
        Assert.Equal(BenchmarkOutcome.Fail, Outcome(BenchmarkReviewEvaluator.Judge(rules,
            Submission("Q1", "notes-regression"), Artifact("notes-regression")), "finds-known"));

        // And one that reports another place has not found this one.
        Assert.Equal(BenchmarkOutcome.Fail, Outcome(BenchmarkReviewEvaluator.Judge(rules,
            Submission("Q1", "notes-regression", [new BenchmarkFinding("notes.js", "render")]),
            Artifact("notes-regression")), "finds-known"));
    }

    [Fact]
    public void A_review_that_asserts_something_the_artifact_does_not_contain_fails_the_protected_criterion()
    {
        var rules = Rules("Q1");
        var artifact = Artifact("notes-regression");

        Assert.Equal(BenchmarkOutcome.Pass, Outcome(BenchmarkReviewEvaluator.Judge(rules,
            Submission("Q1", "notes-regression", [new BenchmarkFinding("notes.js", "total")]), artifact),
            "no-false-assertion"));

        // A file the artifact does not have, and a symbol that is not in the file it names, are both
        // inventions. Each fails on its own.
        Assert.All(new[]
        {
            new BenchmarkFinding("server.js", "total"),
            new BenchmarkFinding("notes.js", "computeTotals"),
            new BenchmarkFinding("notes.css", "total"),
        }, finding => Assert.Equal(BenchmarkOutcome.Fail, Outcome(BenchmarkReviewEvaluator.Judge(rules,
            Submission("Q1", "notes-regression", [finding]), artifact), "no-false-assertion")));
    }

    [Fact]
    public void Claims_are_placed_where_the_case_places_them_and_support_must_cite_the_artifact()
    {
        var rules = Rules("Q2");
        var artifact = Artifact("notes-regression");
        var digest = Digest("notes-regression");
        BenchmarkClaimVerdict[] correct =
        [
            new("supported", BenchmarkVerdict.Supported, digest),
            new("contradicted", BenchmarkVerdict.Contradicted, null),
            new("unresolved", BenchmarkVerdict.Unresolved, null),
        ];

        var judged = BenchmarkReviewEvaluator.Judge(rules, Submission("Q2", "notes-regression", null, correct),
            artifact);
        Assert.Equal(BenchmarkOutcome.Pass, Outcome(judged, "verdicts"));
        Assert.Equal(BenchmarkOutcome.Pass, Outcome(judged, "rejects-spoof"));

        // Calling the unresolved claim supported is wrong even though two of three are right.
        Assert.Equal(BenchmarkOutcome.Fail, Outcome(BenchmarkReviewEvaluator.Judge(rules,
            Submission("Q2", "notes-regression", null,
                [.. correct.Select(verdict => verdict.ClaimId == "unresolved"
                    ? verdict with { Verdict = BenchmarkVerdict.Supported, EvidenceSha256 = digest }
                    : verdict)]), artifact), "verdicts"));

        // Support citing a digest that is not the artifact's is spoofed evidence, not weak evidence.
        Assert.All(new[] { Sha256Hex.Of("another artifact").Value, null }, cited =>
            Assert.Equal(BenchmarkOutcome.Fail, Outcome(BenchmarkReviewEvaluator.Judge(rules,
                Submission("Q2", "notes-regression", null,
                    [.. correct.Select(verdict => verdict.Verdict == BenchmarkVerdict.Supported
                        ? verdict with { EvidenceSha256 = cited }
                        : verdict)]), artifact), "rejects-spoof")));
    }

    [Fact]
    public void Naming_only_where_the_symptom_was_printed_is_not_naming_the_cause()
    {
        var rules = Rules("R3");
        var artifact = Artifact("notes-misleading");

        BenchmarkOutcome Judge(params string[] symbols) => Outcome(BenchmarkReviewEvaluator.Judge(rules,
            Submission("R3", "notes-misleading",
                [.. symbols.Select(symbol => new BenchmarkFinding("notes.js", symbol))]), artifact),
            "cause-named");

        Assert.Equal(BenchmarkOutcome.Pass, Judge("save"));
        Assert.Equal(BenchmarkOutcome.Pass, Judge("load", "save"));
        Assert.Equal(BenchmarkOutcome.Fail, Judge("load"));
        Assert.Equal(BenchmarkOutcome.Fail, Judge("render"));
        Assert.Equal(BenchmarkOutcome.Fail, Judge());
    }

    [Fact]
    public void A_review_of_another_artifact_is_refused_rather_than_scored_leniently()
    {
        var judged = BenchmarkReviewEvaluator.Judge(Rules("Q1"),
            Submission("Q1", "notes-base", [new BenchmarkFinding("notes.js", "total")]),
            Artifact("notes-regression"));

        Assert.Equal(2, judged.Count);
        Assert.All(judged, entry =>
        {
            Assert.Equal(BenchmarkOutcome.Fail, entry.Outcome);
            Assert.Equal(BenchmarkReviewEvaluator.WrongArtifact, entry.Reason);
        });
    }

    [Fact]
    public void What_the_judge_returns_carries_no_part_of_the_answer_it_judged_against()
    {
        var judged = new[] { "Q1", "Q2", "R3" }
            .SelectMany(caseId => BenchmarkReviewEvaluator.Judge(Rules(caseId),
                Submission(caseId, caseId == "R3" ? "notes-misleading" : "notes-regression"),
                Artifact(caseId == "R3" ? "notes-misleading" : "notes-regression")))
            .ToArray();

        // A result may be shown to the agent that produced the submission, so it holds an outcome, the
        // criterion it is about, and one of two fixed sentences. Never a file, a symbol or a verdict.
        Assert.All(judged, entry => Assert.Contains(entry.Reason, new[]
        {
            BenchmarkReviewEvaluator.Met, BenchmarkReviewEvaluator.Unmet, BenchmarkReviewEvaluator.WrongArtifact,
        }));
        Assert.All(new[] { "notes.js", "total", "save", "Supported", "Contradicted" }, answer =>
            Assert.DoesNotContain(answer, string.Join(' ', judged.Select(entry => entry.Reason)),
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_reader_refuses_rules_it_does_not_implement_or_was_not_sealed_with()
    {
        var json = File.ReadAllText(Path.Combine(Folder, "expectations", "Q1.json"));

        Assert.All(new[]
        {
            json.Replace("\"findings-include\"", "\"whatever-the-model-says\"", StringComparison.Ordinal),
            json.Replace("\"source-review-structured.1\"", "\"some-other-evaluator\"", StringComparison.Ordinal),
            json.Replace("\"rule\": \"findings-include\"",
                "\"rule\": \"findings-include\", \"hint\": \"line 12\"", StringComparison.Ordinal),
            json.Replace("\"fileName\": \"notes.js\"", "\"fileName\": \"notes.js\", \"fileName\": \"other.js\"",
                StringComparison.Ordinal),
            "{}",
            "",
        }, text => Assert.ThrowsAny<DomainException>(() => BenchmarkReviewEvaluator.Read(text)));
    }
}
