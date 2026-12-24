using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

/// <summary>
/// The cohort has to be frozen to be worth anything: the same cohort written another way is the same
/// cohort, a cohort that says something different is a different one, and the answers a case is judged
/// against are never in it. AEI-1.1 calls these the manifest controls.
/// </summary>
public sealed class BenchmarkManifestTests
{
    private const string Secret = "the expected total is 15 and the seeded defect is the off-by-one on line 12";

    private static readonly string Model = Sha256Hex.Of("qwen2.5-coder:14b").Value;

    private static BenchmarkCohort Cohort(params BenchmarkCase[] cases) =>
        new("J-pilot", 1, Model, 3, 40, 1_800, 600_000, 3, [BenchmarkArm.DocumentationGrounded,
            BenchmarkArm.DocumentationSuppressed], cases.Length == 0 ? [Case()] : cases);

    private static BenchmarkCase Case(string id = "J1", string? expectations = null) =>
        new(id, "application", "Offline calculation journal", Sha256Hex.Of(expectations ?? Secret).Value,
        [
            new BenchmarkCriterion("arithmetic", "Decimal addition is exact to two places.", BenchmarkTier.Behavioral),
            new BenchmarkCriterion("reload", "History survives a reload.", BenchmarkTier.Behavioral),
        ]);

    [Fact]
    public void The_same_cohort_written_in_another_order_is_the_same_cohort()
    {
        var cohort = Cohort(Case("J1"), Case("J2"));
        var reordered = cohort with
        {
            Cases = [.. cohort.Cases.Reverse()],
            Arms = [.. cohort.Arms.Reverse()],
        };
        var shuffled = reordered with
        {
            Cases = [.. reordered.Cases.Select(entry => entry with { Criteria = [.. entry.Criteria.Reverse()] })],
        };

        Assert.Equal(cohort.Digest(), shuffled.Digest());
    }

    [Fact]
    public void A_cohort_that_says_anything_different_is_a_different_cohort()
    {
        var cohort = Cohort();
        var digest = cohort.Digest();

        Assert.NotEqual(digest, (cohort with { Revision = 2 }).Digest());
        Assert.NotEqual(digest, (cohort with { Repeats = 4 }).Digest());
        Assert.NotEqual(digest, (cohort with { InferenceCallCeiling = 41 }).Digest());
        Assert.NotEqual(digest, (cohort with { ModelDigest = Sha256Hex.Of("another model").Value }).Digest());
        Assert.NotEqual(digest, (cohort with { Arms = [BenchmarkArm.Baseline] }).Digest());
        Assert.NotEqual(digest, Cohort(Case("J1", "different expectations")).Digest());

        // Including the wording of what is asked for, and whether a criterion is allowed to fail.
        var softened = Cohort(Case() with
        {
            Criteria = [new BenchmarkCriterion("arithmetic", "Decimal addition is exact to two places.",
                BenchmarkTier.Behavioral, Mandatory: false), Case().Criteria[1]],
        });
        Assert.NotEqual(digest, softened.Digest());
    }

    [Fact]
    public void A_cohort_that_is_not_well_formed_is_refused_rather_than_repaired()
    {
        var cohort = Cohort();
        var cases = new[]
        {
            cohort with { Revision = 0 },
            cohort with { Repeats = 0 },
            cohort with { Repeats = BenchmarkCohort.MaximumRepeats + 1 },
            cohort with { InferenceCallCeiling = 0 },
            cohort with { ElapsedSecondsCeiling = 0 },
            cohort with { ManifestId = "not a manifest id" },
            cohort with { ModelDigest = "not a digest" },
            cohort with { Cases = [] },
            cohort with { Arms = [] },
            cohort with { Arms = [BenchmarkArm.Baseline, BenchmarkArm.Baseline] },
            Cohort(Case("J1"), Case("J1")),
            Cohort(Case() with { ExpectationsSha256 = "unsealed" }),
            Cohort(Case() with { Title = new string('t', BenchmarkCohort.MaximumTitle + 1) }),
            Cohort(Case() with { Criteria = [] }),
            Cohort(Case() with
            {
                Criteria = [new BenchmarkCriterion("arithmetic", "Exact.", BenchmarkTier.Behavioral),
                    new BenchmarkCriterion("arithmetic", "Exact again.", BenchmarkTier.Behavioral)],
            }),
            Cohort(Case() with
            {
                Criteria = [new BenchmarkCriterion("style", "Tidy.", BenchmarkTier.SourceOnly, Mandatory: false)],
            }),
            Cohort(Case() with
            {
                Criteria = [new BenchmarkCriterion("arithmetic",
                    new string('s', BenchmarkCohort.MaximumStatement + 1), BenchmarkTier.Behavioral)],
            }),
        };

        Assert.All(cases, invalid => Assert.Throws<DomainException>(() => invalid.Require()));
        Assert.All(cases, invalid => Assert.Throws<DomainException>(() => invalid.Digest()));

        // And a case the cohort does not hold is never answered with a near match.
        Assert.Throws<DomainException>(() => cohort.Case("J2"));
    }

    [Fact]
    public void The_answers_a_case_is_judged_against_are_not_in_the_manifest()
    {
        var cohort = Cohort();

        // Everything an agent could be shown, serialized as widely as this record allows.
        var written = JsonSerializer.Serialize(cohort) + System.Text.Encoding.UTF8.GetString(CanonicalJson.Serialize(new { cohort.Cases })) +
            string.Join("\n", cohort.Cases.SelectMany(entry =>
                entry.Criteria.Select(criterion => criterion.Statement).Append(entry.Title)));

        Assert.DoesNotContain("off-by-one", written, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("expected total", written, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, written, StringComparison.Ordinal);

        // What is there is the digest of the sealed expectations, which proves which answers were
        // sealed without saying what they are.
        Assert.Contains(Sha256Hex.Of(Secret).Value, written, StringComparison.Ordinal);
    }
}
