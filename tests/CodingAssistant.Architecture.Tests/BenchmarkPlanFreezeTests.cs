using System.Text.Json;
using CodingAssistant.Application.Benchmark;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Architecture.Tests;

/// <summary>
/// The frozen running order for the AEI-1 cohort, checked as a repository asset: the order on disk is
/// the one the plan rules produce from the frozen seed, nothing but the seed moves it, and the plan
/// still dispatches nothing.
/// </summary>
public sealed class BenchmarkPlanFreezeTests
{
    private static string Folder => Path.Combine(Repository.Root, "benchmarks", "aei1");

    private static BenchmarkCohort Cohort() =>
        BenchmarkCohortFile.Read(File.ReadAllText(Path.Combine(Folder, "cohort.json")));

    private static JsonElement Frozen() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "plan.json"))).RootElement;

    private static BenchmarkParameters Parameters(string runtimeDigest)
    {
        var frozen = Frozen().GetProperty("parameters");
        return new BenchmarkParameters(runtimeDigest, frozen.GetProperty("temperatureMilli").GetInt32(),
            frozen.GetProperty("topPMilli").GetInt32(), frozen.GetProperty("samplingSeed").GetInt32(),
            frozen.GetProperty("contextTokens").GetInt32(), frozen.GetProperty("orderSeed").GetInt32(),
            frozen.GetProperty("resetProjectBetweenTrials").GetBoolean());
    }

    [Fact]
    public void The_running_order_on_disk_is_the_one_the_plan_rules_produce()
    {
        var cohort = Cohort();
        var frozen = Frozen();
        Assert.Equal(cohort.Digest(), frozen.GetProperty("cohortSha256").GetString());
        Assert.Equal(cohort.Revision, frozen.GetProperty("revision").GetInt32());

        var plan = BenchmarkPlan.Create(cohort, Parameters(Sha256Hex.Of("any runtime").Value));
        var expected = frozen.GetProperty("order").EnumerateArray()
            .Select(row => (row.GetProperty("order").GetInt32(), row.GetProperty("pairId").GetString(),
                row.GetProperty("arm").GetString()))
            .ToArray();

        Assert.Equal(48, expected.Length);
        var produced = plan.Trials
            .Select(trial => (trial.Order, (string?)trial.PairId, (string?)trial.Arm.ToString())).ToArray();
        Assert.Equal<IEnumerable<(int, string?, string?)>>(expected, produced);

        // Eight cases, three repeats, two arms, and the same number of trials of each case in each arm.
        Assert.All(cohort.Cases, entry => Assert.All(cohort.Arms, arm => Assert.Equal(cohort.Repeats,
            plan.Trials.Count(trial => trial.CaseId == entry.CaseId && trial.Arm == arm))));
    }

    [Fact]
    public void The_runtime_moves_the_plan_without_moving_the_order()
    {
        var cohort = Cohort();
        var first = BenchmarkPlan.Create(cohort, Parameters(Sha256Hex.Of("runtime one").Value));
        var second = BenchmarkPlan.Create(cohort, Parameters(Sha256Hex.Of("runtime two").Value));

        // The order is seeded and so does not depend on the runtime; the plan's identity does, because a
        // runtime change invalidates the pairing. That is why plan.json freezes the order and not the
        // digest: the digest cannot be known before the AEI-1.4 preflight reads the host.
        Assert.Equal(first.Trials, second.Trials);
        Assert.NotEqual(first.Digest(), second.Digest());
        Assert.Contains("not known until the AEI-1.4 preflight",
            Frozen().GetProperty("note").GetString() ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public void The_benchmark_module_starts_nothing_and_schedules_nothing()
    {
        // Everything the module may not do, anywhere in it. No second scheduler, no dispatch path of
        // its own, no clock and no randomness: a cohort, a plan, a score and a report are decided from
        // their inputs or not at all.
        // Named as the thing itself, not as a substring: "Process" alone also matches a processor's
        // name and this process's own runtime, which are readings and not started programs.
        string[] never =
        [
            "HttpClient", "System.Diagnostics", "Process.Start", "ProcessStartInfo", "new Thread",
            "Timer", "IHostedService", "DbContext", "new Random", "DateTime.Now", "DateTimeOffset.UtcNow",
        ];

        // And, in the layer that decides outcomes, nothing that could wait on anything either. The
        // layer above it may declare a port and await it — reading this host is reading, not deciding —
        // so these three are checked only against the pure layer.
        string[] pureOnly = ["async ", "await ", "Task<"];

        var pure = Directory.GetFiles(Path.Combine(Repository.Root, "src", "CodingAssistant.Domain",
            "Benchmark"), "*.cs", SearchOption.AllDirectories);
        var ports = Directory.GetFiles(Path.Combine(Repository.Root, "src", "CodingAssistant.Application",
            "Benchmark"), "*.cs", SearchOption.AllDirectories);

        Assert.NotEmpty(pure);
        Assert.NotEmpty(ports);
        Assert.All([.. pure, .. ports], file => Assert.All(never,
            forbidden => Assert.DoesNotContain(forbidden, File.ReadAllText(file), StringComparison.Ordinal)));
        Assert.All(pure, file => Assert.All(pureOnly,
            forbidden => Assert.DoesNotContain(forbidden, File.ReadAllText(file), StringComparison.Ordinal)));

        // The reading, where it is allowed to wait, waits only on ports the application already had.
        var reader = File.ReadAllText(Path.Combine(Repository.Root, "src", "CodingAssistant.Application",
            "Benchmark", "BenchmarkHostService.cs"));
        Assert.Contains("IModelCatalog", reader, StringComparison.Ordinal);
        Assert.Contains("ILocalOllamaVersion", reader, StringComparison.Ordinal);
        Assert.DoesNotContain("new Uri", reader, StringComparison.Ordinal);
    }
}
