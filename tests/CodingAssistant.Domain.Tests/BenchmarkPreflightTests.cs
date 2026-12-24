using CodingAssistant.Domain;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

/// <summary>
/// The preflight: that it reads as a readback and decides only by refusing, that it completes the
/// runtime a plan's identity was waiting on, and that it authorizes nothing by itself.
/// </summary>
public sealed class BenchmarkPreflightTests
{
    private static readonly string Model = Sha256Hex.Of("qwen2.5-coder:14b").Value;
    private static readonly DateTimeOffset Read = new(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);

    private static BenchmarkCohort Cohort() => new("preflight", 1, Model, 2, 40, 1_800, 600_000, 3,
        [BenchmarkArm.DocumentationGrounded, BenchmarkArm.DocumentationSuppressed],
        [new BenchmarkCase("C1", "change", "Case one", Sha256Hex.Of("case").Value,
            [new BenchmarkCriterion("works", "It works.", BenchmarkTier.Behavioral, VerifierId: "chromium.1")])]);

    private static BenchmarkHost Host() => new("10.0.100", "22.11.0", "0.5.4", "AMD Ryzen 9 7950X", 32,
        65_536, true, Model);

    private static BenchmarkPreflight Preflight(BenchmarkCohort cohort, BenchmarkPlan plan) =>
        new(HexId.New(), BenchmarkEvidenceKind.ActualModel, Host(), cohort.Digest(), cohort.Revision,
            BenchmarkPreflight.Order(plan), cohort.InferenceCallCeiling, cohort.ElapsedSecondsCeiling,
            cohort.TokenCeiling, cohort.RepairAttemptCeiling, RoundCaptureQualified: true,
            GeneratedExecutionEnabled: false, HoldoutUntouched: true, Read);

    private static BenchmarkPlan Plan(BenchmarkCohort cohort, BenchmarkPreflight? preflight = null) =>
        BenchmarkPlan.Create(cohort, new BenchmarkParameters(
            preflight?.RuntimeDigest() ?? Sha256Hex.Of("unread runtime").Value, 0, 900, 11, 8_192, 7, true));

    private static BenchmarkAuthorization Authorization(BenchmarkCohort cohort, BenchmarkPlan plan) =>
        new(HexId.New(), cohort.Digest(), BenchmarkPreflight.Order(plan), cohort.ModelDigest,
            Read.AddHours(-1));

    [Fact]
    public void A_read_host_on_the_pinned_model_with_the_owners_phrase_may_begin()
    {
        var cohort = Cohort();
        var plan = Plan(cohort);
        var preflight = Preflight(cohort, plan);

        var readiness = preflight.Readiness(cohort, plan, Authorization(cohort, plan));

        Assert.True(readiness.MayBegin);
        Assert.Empty(readiness.Blocked);
    }

    [Fact]
    public void The_preflight_is_the_runtime_the_plans_identity_was_waiting_on()
    {
        var cohort = Cohort();
        var preflight = Preflight(cohort, Plan(cohort));
        var plan = Plan(cohort, preflight);

        // AEI-1.3 could freeze the order but not the plan digest, because a plan's identity includes
        // its runtime and no host had been read. This is that reading, and it is a digest over the
        // versions, the hardware and the installed model.
        Assert.Equal(preflight.RuntimeDigest(), plan.Parameters.RuntimeDigest);
        Assert.NotEqual(Plan(cohort).Digest(), plan.Digest());

        // A different host is a different runtime, so the same order is a different plan under it.
        var elsewhere = preflight with { Host = Host() with { OllamaVersion = "0.5.5" } };
        Assert.NotEqual(preflight.RuntimeDigest(), elsewhere.RuntimeDigest());
        Assert.Equal(preflight.RuntimeDigest(), (preflight with { PreflightId = HexId.New() }).RuntimeDigest());
    }

    [Theory]
    [InlineData("another-model", BenchmarkPreflight.NotPinnedModel)]
    [InlineData("unread-host", BenchmarkPreflight.NotRead)]
    [InlineData("sandbox", BenchmarkPreflight.Simulated)]
    [InlineData("wider-cap", BenchmarkPreflight.WiderCap)]
    [InlineData("no-capture", BenchmarkPreflight.NoCapture)]
    [InlineData("execution-on", BenchmarkPreflight.ExecutionEnabled)]
    [InlineData("holdout-seen", BenchmarkPreflight.HoldoutTouched)]
    [InlineData("other-cohort", BenchmarkPreflight.OtherCohort)]
    [InlineData("other-order", BenchmarkPreflight.OtherOrder)]
    public void Each_thing_that_must_be_true_blocks_by_name_when_it_is_not(string fault, string expected)
    {
        var cohort = Cohort();
        var plan = Plan(cohort);
        var preflight = Preflight(cohort, plan);
        preflight = fault switch
        {
            "another-model" => preflight with { Host = Host() with { InstalledModelDigest = Sha256Hex.Of("other").Value } },
            "unread-host" => preflight with { Host = Host() with { OllamaVersion = "" } },
            "sandbox" => preflight with { Kind = BenchmarkEvidenceKind.Sandbox },
            "wider-cap" => preflight with { TokenCeiling = cohort.TokenCeiling + 1 },
            "no-capture" => preflight with { RoundCaptureQualified = false },
            "execution-on" => preflight with { GeneratedExecutionEnabled = true },
            "holdout-seen" => preflight with { HoldoutUntouched = false },
            "other-cohort" => preflight with { Revision = 2 },
            _ => preflight with { PlanOrderSha256 = Sha256Hex.Of("another order").Value },
        };

        var readiness = preflight.Readiness(cohort, plan, Authorization(cohort, plan));

        Assert.False(readiness.MayBegin);
        Assert.Contains(expected, readiness.Blocked);
    }

    [Fact]
    public void A_preflight_authorizes_nothing_by_itself()
    {
        var cohort = Cohort();
        var plan = Plan(cohort);
        var preflight = Preflight(cohort, plan);
        var granted = Authorization(cohort, plan);

        // Every check passing is not permission. The owner's phrase over this cohort is, and nothing
        // in the preflight can produce it.
        Assert.Contains(BenchmarkPreflight.NotAuthorized,
            preflight.Readiness(cohort, plan, authorization: null).Blocked);
        Assert.Equal("APPROVE BENCHMARK TRIALS " + cohort.Digest(), granted.Confirmation());

        // An authorization for another cohort, another order, another model, or granted after the host
        // was read, authorizes nothing here.
        Assert.All(new[]
        {
            granted with { CohortSha256 = Sha256Hex.Of("another cohort").Value },
            granted with { PlanOrderSha256 = Sha256Hex.Of("another order").Value },
            granted with { ModelDigest = Sha256Hex.Of("another model").Value },
            granted with { GrantedUtc = Read.AddHours(1) },
            granted with { GrantedUtc = default },
        }, candidate => Assert.Contains(BenchmarkPreflight.NotAuthorized,
            preflight.Readiness(cohort, plan, candidate).Blocked));
    }

    [Fact]
    public void A_baseline_from_trials_no_preflight_allowed_earns_nothing()
    {
        var cohort = Cohort();
        var plan = Plan(cohort);
        var preflight = Preflight(cohort, plan);
        var allowed = preflight.Readiness(cohort, plan, Authorization(cohort, plan));
        var refused = preflight.Readiness(cohort, plan, authorization: null);

        var run = new BenchmarkRun(HexId.New(), cohort.Digest(), cohort.Revision, "C1",
            BenchmarkArm.DocumentationGrounded, 1, plan.Trials.First(trial =>
                trial.Arm == BenchmarkArm.DocumentationGrounded).Order, cohort.ModelDigest,
            Sha256Hex.Of("artifact").Value, HexId.New(), 10, 60, null, 1_000, 200, 0);
        var report = BenchmarkReport.Compose(cohort, plan, [run], [], BenchmarkEvidenceKind.ActualModel,
            HexId.New());

        // The report is incomplete for other reasons too; what matters here is that the absence of an
        // allowing preflight is one of them, and that it goes away when the owner has allowed it.
        Assert.Contains(BenchmarkMarker.NotPreflighted,
            BenchmarkMarker.Evaluate(cohort, report, report, null, refused).Unmet);
        Assert.Contains(BenchmarkMarker.NotPreflighted,
            BenchmarkMarker.Evaluate(cohort, report, report, null, readiness: null).Unmet);
        Assert.DoesNotContain(BenchmarkMarker.NotPreflighted,
            BenchmarkMarker.Evaluate(cohort, report, report, null, allowed).Unmet);
    }

    [Fact]
    public void A_host_that_was_not_read_is_refused_rather_than_filled_in()
    {
        Assert.All(new[]
        {
            Host() with { DotnetVersion = "" },
            Host() with { NodeVersion = " 22.11.0" },
            Host() with { OllamaVersion = new string('9', 65) },
            Host() with { Cpu = "" },
            Host() with { LogicalCores = 0 },
            Host() with { MemoryMegabytes = 511 },
            Host() with { InstalledModelDigest = "not a digest" },
        }, host => Assert.Throws<DomainException>(() => host.Require()));
    }
}
