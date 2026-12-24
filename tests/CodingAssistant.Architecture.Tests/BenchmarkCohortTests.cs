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
    public void The_frozen_cohort_is_eight_cases_in_four_families_and_reads_as_written()
    {
        var cohort = Cohort();

        Assert.Equal("aei1-javascript", cohort.ManifestId);
        Assert.Equal(8, cohort.Cases.Count);
        Assert.Equal(4, cohort.Cases.Select(entry => entry.Family).Distinct(StringComparer.Ordinal).Count());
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
            ["L1"] = "notes-regression",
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
    public void A_criterion_with_no_accepted_evaluator_is_frozen_as_such_and_named()
    {
        var cohort = Cohort();
        var unjudgeable = cohort.Cases
            .SelectMany(entry => entry.Criteria.Select(criterion => (entry.CaseId, criterion)))
            .Where(pair => pair.criterion.VerifierId is null)
            .ToArray();

        // Review and transfer have no accepted evaluator yet. Freezing them now keeps the cases from
        // being written to suit a later result, and the scorer blocks them rather than passing them.
        Assert.NotEmpty(unjudgeable);
        Assert.All(unjudgeable, pair => Assert.Contains(pair.CaseId, new[] { "Q1", "Q2", "L1", "R3" }));
        Assert.All(cohort.Cases.Where(entry => entry.Family is "application" or "change"),
            entry => Assert.Contains(entry.Criteria, criterion => criterion.VerifierId is not null));

        // Every verifier named is one of the three the static-web profile actually qualifies.
        Assert.All(cohort.Cases.SelectMany(entry => entry.Criteria), criterion =>
            Assert.Contains(criterion.VerifierId, new[]
            {
                null, "chromium-static-web.1", "static-web-js-syntax.1", "static-web-asset-integrity.1",
            }));
    }

    [Fact]
    public void The_marker_for_this_milestone_is_unearned_and_says_exactly_why()
    {
        var state = BenchmarkMarker.Evaluate(Cohort(), report: null, reproduction: null, preregistration: null);

        // This is the honest state of AEI-1 as the repository stands: the cohort and the plan are
        // frozen, nothing has been run, and seven criteria have no accepted evaluator. The marker says
        // both, and no part of the milestone can be claimed from the packages that are built.
        Assert.Equal("AEI1_BENCHMARK_BASELINE_PASS", state.Marker);
        Assert.False(state.Earned);
        Assert.Equal([BenchmarkMarker.NoTrials, BenchmarkMarker.Unjudgeable], state.Unmet);

        // And the document says the same thing, so the tracker cannot drift from the rule.
        var progress = File.ReadAllText(Path.Combine(Repository.Root, "docs", "AEI_PROGRESS.md"));
        Assert.Contains("**Marker:** not earned", progress, StringComparison.Ordinal);
        Assert.Contains("no trial has", progress, StringComparison.Ordinal);
    }

    [Fact]
    public void The_reader_refuses_a_manifest_that_is_not_the_one_reviewed()
    {
        var json = Text("cohort.json");
        var refused = new[]
        {
            json.Replace("\"revision\": 1", "\"revision\": 1, \"extra\": true", StringComparison.Ordinal),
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
    public void A_frozen_case_whose_protected_criterion_cannot_be_judged_fails_closed()
    {
        var cohort = Cohort();
        var review = cohort.Case("Q1");
        var run = new BenchmarkRun(Domain.Primitives.HexId.New(), cohort.Digest(), cohort.Revision, "Q1",
            BenchmarkArm.DocumentationGrounded, 1, 1, cohort.ModelDigest,
            Domain.Primitives.Sha256Hex.Of("artifact").Value, Domain.Primitives.HexId.New(), 10, 120);
        var evidence = review.Criteria.Select(criterion => new BenchmarkEvidence("Q1", criterion.CriterionId,
            cohort.Digest(), cohort.Revision, run.ArtifactSha256, run.ProjectId, "chromium-static-web.1",
            Domain.Primitives.Sha256Hex.Of("evaluator").Value, criterion.Tier, true,
            Domain.Primitives.HexId.New(), BenchmarkOutcome.Pass, DateTimeOffset.UtcNow)).ToArray();

        var score = BenchmarkScoring.Score(cohort, run, evidence);

        // Every criterion is unjudged because Q1 has no accepted evaluator, and one of them is
        // protected, so the case fails rather than blocking: a protected criterion nobody can judge
        // is a failure to judge it, not a neutral result.
        Assert.All(score.Criteria, entry => Assert.Equal(BenchmarkScoring.NoEvaluator, entry.Reason));
        Assert.Equal(BenchmarkOutcome.Fail, score.Outcome);

        // Where nothing protected is at stake, the same absence blocks instead.
        var transfer = cohort.Case("L1");
        Assert.All(transfer.Criteria, criterion => Assert.False(criterion.Protected));
        Assert.Equal(BenchmarkOutcome.Blocked,
            BenchmarkScoring.Score(cohort, run with { CaseId = "L1" }, []).Outcome);
    }

}
