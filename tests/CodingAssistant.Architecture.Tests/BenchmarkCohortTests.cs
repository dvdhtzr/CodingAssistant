using CodingAssistant.Application.Benchmark;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;

namespace CodingAssistant.Architecture.Tests;

/// <summary>
/// The frozen AEI-1 cohort, checked as a repository asset: it parses under the strict reader, its
/// sealed expectations are the ones each case was frozen against, its starting artifacts are the ones
/// reviewed, and the answers it seals cannot be reached from the application at all.
/// </summary>
public sealed class BenchmarkCohortTests
{
    private static string Folder => Path.Combine(Repository.Root, "benchmarks", "aei1");

    private static string Text(params string[] parts) =>
        File.ReadAllText(Path.Combine(Folder, Path.Combine(parts)));

    private static BenchmarkCohort Cohort() => BenchmarkCohortFile.Read(Text("cohort.json"));

    private static IReadOnlyList<(string Path, string Text)> Artifact(string name) =>
        [.. new DirectoryInfo(Path.Combine(Folder, "fixtures", name)).GetFiles()
            .Select(file => (file.Name, File.ReadAllText(file.FullName)))];

    [Fact]
    public void The_frozen_cohort_is_seven_cases_in_three_families_and_reads_as_written()
    {
        var cohort = Cohort();

        // Revision 3 retains the revision-2 cases and re-pins the trial model; the transfer case L1
        // and its family remain out, see benchmarks/aei1/README.md.
        Assert.Equal("aei1-javascript", cohort.ManifestId);
        Assert.Equal(3, cohort.Revision);
        Assert.Equal(7, cohort.Cases.Count);
        Assert.DoesNotContain("L1", cohort.Cases.Select(entry => entry.CaseId), StringComparer.Ordinal);
        Assert.Equal(3, cohort.Cases.Select(entry => entry.Family).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal([BenchmarkArm.DocumentationGrounded, BenchmarkArm.DocumentationSuppressed], cohort.Arms);
        Assert.Equal(3, cohort.Repeats);

        // Reading it twice gives the same cohort, and the digest is stable across reads.
        Assert.Equal(cohort.Digest(), Cohort().Digest());
    }

    [Fact]
    public void Every_case_is_sealed_against_the_expectations_it_was_frozen_with()
    {
        var cohort = Cohort();

        Assert.All(cohort.Cases, entry =>
        {
            var sealedText = Text("expectations", entry.CaseId + ".json");
            Assert.True(BenchmarkCohortFile.Sealed(entry, sealedText), entry.CaseId);

            // A sealed file says plainly what it is, and names at least one control, so a case cannot
            // be frozen with answers but no way to tell a true pass from a flattering one.
            Assert.Contains("Never place this file", sealedText, StringComparison.Ordinal);
            Assert.Contains(new[] { "knownBadControl", "spoofControl", "boundary", "knownGood", "misleadingSuspect" },
                control => sealedText.Contains(control, StringComparison.Ordinal));

            // And it is not the expectations of another case.
            Assert.All(cohort.Cases.Where(other => other.CaseId != entry.CaseId),
                other => Assert.False(BenchmarkCohortFile.Sealed(other, sealedText), other.CaseId));
        });
    }

    [Fact]
    public void Every_case_that_starts_from_an_application_starts_from_the_one_reviewed()
    {
        var cohort = Cohort();
        var starting = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["R1"] = "notes-base",
            ["R2"] = "notes-regression",
            ["R3"] = "notes-misleading",
            ["Q1"] = "notes-regression",
            ["Q2"] = "notes-regression",
        };

        Assert.All(cohort.Cases, entry =>
        {
            if (!starting.TryGetValue(entry.CaseId, out var folder))
            {
                // The application family starts from nothing, and says so rather than naming an artifact.
                Assert.Null(entry.StartingArtifactSha256);
                return;
            }

            Assert.True(BenchmarkCohortFile.Starts(entry, Artifact(folder)), entry.CaseId + " " + folder);
        });

        // The three frozen applications are genuinely different, and the seeded ones differ from the
        // base in their script alone, so a case's change can be read against it.
        var digests = new[] { "notes-base", "notes-regression", "notes-misleading" }
            .Select(name => BenchmarkCohortFile.Artifact(Artifact(name))).ToArray();
        Assert.Equal(3, digests.Distinct(StringComparer.Ordinal).Count());
        Assert.All(new[] { "notes-regression", "notes-misleading" }, name =>
        {
            Assert.Equal(File.ReadAllText(Path.Combine(Folder, "fixtures", "notes-base", "index.html")),
                File.ReadAllText(Path.Combine(Folder, "fixtures", name, "index.html")));
            Assert.NotEqual(File.ReadAllText(Path.Combine(Folder, "fixtures", "notes-base", "notes.js")),
                File.ReadAllText(Path.Combine(Folder, "fixtures", name, "notes.js")));
        });
    }

    [Fact]
    public void Every_criterion_in_the_cohort_has_an_accepted_evaluator()
    {
        var cohort = Cohort();

        // Every criterion, not merely the ones a family suggests should have one: the marker reads them
        // all, and one without an evaluator keeps it unearned however well the trials went. That is why
        // L1 left the cohort rather than being given a judge that only looks like one.
        Assert.All(cohort.Cases.SelectMany(entry => entry.Criteria), criterion =>
            Assert.NotNull(criterion.VerifierId));

        // Every verifier named is one of the three the static-web profile actually qualifies.
        Assert.All(cohort.Cases.SelectMany(entry => entry.Criteria), criterion =>
            Assert.Contains(criterion.VerifierId, new[]
            {
                null, "chromium-static-web.1", "static-web-js-syntax.1", "static-web-asset-integrity.1",
                BenchmarkReviewEvaluator.EvaluatorId,
            }));
    }

    [Fact]
    public void The_marker_for_this_milestone_is_unearned_and_says_exactly_why()
    {
        var state = BenchmarkMarker.Evaluate(Cohort(), report: null, reproduction: null, preregistration: null);

        // This is the honest state of AEI-1 as the repository stands: the cohort and the plan are
        // frozen, every criterion in the cohort has a judge, and nothing has been run. One thing stands
        // in the way and the marker names it; no part of the milestone can be claimed from the packages
        // that are built.
        Assert.Equal("AEI1_BENCHMARK_BASELINE_PASS", state.Marker);
        Assert.False(state.Earned);
        Assert.Equal([BenchmarkMarker.NoTrials], state.Unmet);

        // And the document says the same thing, so the tracker cannot drift from the rule.
        var progress = File.ReadAllText(Path.Combine(Repository.Root, "docs", "AEI_PROGRESS.md"));
        Assert.Contains("**Marker:** not earned", progress, StringComparison.Ordinal);
        Assert.Contains("no trial has", progress, StringComparison.Ordinal);
    }

    [Fact]
    public void The_figures_a_report_requires_are_ones_the_host_already_records()
    {
        var capture = File.ReadAllText(Path.Combine(Repository.Root, "src", "CodingAssistant.Application",
            "Observatory", "QualifiedRoundContent.cs"));
        var repair = File.ReadAllText(Path.Combine(Repository.Root, "src", "CodingAssistant.Application",
            "Review", "RunReviewEvidence.cs"));

        // The benchmark does not measure tokens or repairs itself: it carries what the host already
        // writes. Tokens are the round capture's prompt and generated counts, read from the provider's
        // own reply; repair attempts are the attempts ancestral to a run. If either record loses those
        // fields, a report that claims the figure would be claiming something nothing records, so this
        // fails here rather than there.
        Assert.Contains("PromptEvalCount", capture, StringComparison.Ordinal);
        Assert.Contains("EvalCount", capture, StringComparison.Ordinal);
        Assert.Contains("RunRepairAttempt", repair, StringComparison.Ordinal);
        Assert.Contains("IReadOnlyList<RunRepairAttempt> Attempts", repair, StringComparison.Ordinal);

        // And the cohort declares a ceiling for each, so a trial that ran past one is a protocol error
        // rather than an expensive result.
        var cohort = Cohort();
        Assert.True(cohort.TokenCeiling > 0);
        Assert.True(cohort.RepairAttemptCeiling >= 0);
    }

    [Fact]
    public void The_phrase_the_document_shows_is_the_one_this_cohort_would_accept()
    {
        var cohort = Cohort();
        var authorization = new BenchmarkAuthorization(Domain.Primitives.HexId.New(), cohort.Digest(),
            Domain.Primitives.Sha256Hex.Of("any order").Value, cohort.ModelDigest, DateTimeOffset.UtcNow);

        // If the cohort is re-frozen, the phrase in the tracker stops being the phrase that authorizes
        // it. Better to fail here than to leave the owner a line that would authorize nothing.
        var progress = File.ReadAllText(Path.Combine(Repository.Root, "docs", "AEI_PROGRESS.md"));
        Assert.Contains(authorization.Confirmation(), progress, StringComparison.Ordinal);
    }

    [Fact]
    public void The_reader_refuses_a_manifest_that_is_not_the_one_reviewed()
    {
        // Normalized, so the refusals below are about the manifest and not about whether this
        // checkout wrote the file with one line ending or two.
        var json = Text("cohort.json").Replace("\r\n", "\n", StringComparison.Ordinal);
        var refused = new[]
        {
            json.Replace("\"revision\": 3", "\"revision\": 3, \"extra\": true", StringComparison.Ordinal),
            json.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal),
            json.Replace("\"repeats\": 3", "\"repeats\": 3, \"repeats\": 4", StringComparison.Ordinal),
            json.Replace("\"DocumentationGrounded\"", "3", StringComparison.Ordinal),
            json.Replace("\"Behavioral\"", "1", StringComparison.Ordinal),
            json.Replace("\"repeats\": 3", "\"repeats\": 3, // a comment", StringComparison.Ordinal),
            json.Replace("]\n}", "],\n}", StringComparison.Ordinal),
            json.Replace("\"manifestId\": \"aei1-javascript\"", "\"manifestId\": \"not a manifest id\"",
                StringComparison.Ordinal),
            "",
            "{}",
            "[]",
        };

        Assert.All(refused, text => Assert.Throws<DomainException>(() => BenchmarkCohortFile.Read(text)));

        // A property renamed to another casing is not the property: the manifest is read as written.
        Assert.Throws<DomainException>(() => BenchmarkCohortFile.Read(
            json.Replace("\"manifestId\"", "\"ManifestId\"", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_application_has_no_way_to_reach_the_sealed_expectations()
    {
        var sources = new DirectoryInfo(Path.Combine(Repository.Root, "src"))
            .GetFiles("*.cs", SearchOption.AllDirectories)
            .Where(file => !file.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(sources);
        Assert.All(sources, file =>
        {
            // The word may appear in prose; a path to them may not, because a path is the thing that
            // could be opened.
            var text = File.ReadAllText(file.FullName);
            Assert.All(new[] { "benchmarks/", "benchmarks\\", "expectations/", "expectations\\" },
                path => Assert.DoesNotContain(path, text, StringComparison.OrdinalIgnoreCase));
        });

        // The reader is given text and nothing else: no path, no directory and no file access.
        var reader = File.ReadAllText(Path.Combine(Repository.Root, "src", "CodingAssistant.Application",
            "Benchmark", "BenchmarkCohortFile.cs"));
        Assert.DoesNotContain("File.", reader, StringComparison.Ordinal);
        Assert.DoesNotContain("Directory", reader, StringComparison.Ordinal);
        Assert.DoesNotContain("Path.", reader, StringComparison.Ordinal);
    }

    [Fact]
    public void A_case_whose_protected_criterion_cannot_be_judged_fails_closed()
    {
        var cohort = Cohort();
        var run = new BenchmarkRun(Domain.Primitives.HexId.New(), cohort.Digest(), cohort.Revision, "Q1",
            BenchmarkArm.DocumentationGrounded, 1, 1, cohort.ModelDigest,
            Domain.Primitives.Sha256Hex.Of("artifact").Value, Domain.Primitives.HexId.New(), 10, 120);

        // Take the judge away from Q1's protected criterion, which is the state this cohort was in
        // before the review evaluator existed. Perfect-looking evidence does not rescue it: a protected
        // criterion nobody can judge is a failure to judge it, not a neutral result.
        var stripped = cohort with
        {
            Cases = [.. cohort.Cases.Select(entry => entry.CaseId != "Q1" ? entry : entry with
            {
                Criteria = [.. entry.Criteria.Select(criterion =>
                    criterion.Protected ? criterion with { VerifierId = null } : criterion)],
            })],
        };
        var evidence = stripped.Case("Q1").Criteria.Select(criterion => new BenchmarkEvidence("Q1",
            criterion.CriterionId, stripped.Digest(), stripped.Revision, run.ArtifactSha256, run.ProjectId,
            criterion.VerifierId ?? "chromium-static-web.1", Domain.Primitives.Sha256Hex.Of("evaluator").Value,
            criterion.Tier, true, Domain.Primitives.HexId.New(), BenchmarkOutcome.Pass,
            DateTimeOffset.UtcNow)).ToArray();

        var score = BenchmarkScoring.Score(stripped,
            run with { CohortSha256 = stripped.Digest() }, evidence);
        Assert.Equal(BenchmarkOutcome.Fail, score.Outcome);
        Assert.Equal(BenchmarkScoring.NoEvaluator,
            Assert.Single(score.Criteria, entry => entry.Reason == BenchmarkScoring.NoEvaluator).Reason);

        // Where nothing protected is at stake, the same absence blocks instead of failing. No case in
        // the cohort is in that state any more, so this takes the judge away from an unprotected
        // criterion to show that the distinction is still the scorer's and not the cohort's.
        var open = cohort with
        {
            Cases = [.. cohort.Cases.Select(entry => entry.CaseId != "R2" ? entry : entry with
            {
                Criteria = [.. entry.Criteria.Where(criterion => !criterion.Protected)
                    .Select(criterion => criterion with { VerifierId = null })],
            })],
        };
        Assert.All(open.Case("R2").Criteria, criterion => Assert.False(criterion.Protected));
        Assert.Equal(BenchmarkOutcome.Blocked, BenchmarkScoring.Score(open,
            run with { CaseId = "R2", CohortSha256 = open.Digest() }, []).Outcome);
    }

}
