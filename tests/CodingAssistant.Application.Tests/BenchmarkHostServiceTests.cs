using CodingAssistant.Application.Benchmark;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

/// <summary>
/// Reading this host for a preflight: that it reports what it could not read instead of filling it in,
/// that an unread value makes the preflight block, and that it asks only the ports the application
/// already had.
/// </summary>
public sealed class BenchmarkHostServiceTests
{
    private const string Model = "qwen2.5-coder:14b";
    private static readonly string Digest = Sha256Hex.Of(Model).Value;
    private static readonly DateTimeOffset Read = new(2026, 12, 24, 20, 0, 0, TimeSpan.Zero);

    private sealed class Catalog(string? digest) : IModelCatalog
    {
        public List<string> Asked { get; } = [];

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<string>>([Model]);

        public Task<string?> DigestAsync(string model, CancellationToken cancellation)
        {
            Asked.Add(model);
            return Task.FromResult(digest);
        }
    }

    private sealed class Version(string? reported) : ILocalOllamaVersion
    {
        public Task<string?> ReadAsync(CancellationToken cancellation) => Task.FromResult(reported);
    }

    private static BenchmarkCohort Cohort() => new("gathering", 1, Digest, 2, 40, 1_800, 600_000, 3,
        [BenchmarkArm.DocumentationGrounded, BenchmarkArm.DocumentationSuppressed],
        [new BenchmarkCase("C1", "change", "Case one", Sha256Hex.Of("case").Value,
            [new BenchmarkCriterion("works", "It works.", BenchmarkTier.Behavioral, VerifierId: "chromium.1")])]);

    private static BenchmarkPlan Plan(BenchmarkCohort cohort, BenchmarkPreflight? preflight = null) =>
        BenchmarkPlan.Create(cohort, new BenchmarkParameters(
            preflight?.RuntimeDigest() ?? Sha256Hex.Of("unread").Value, 0, 900, 11, 8_192, 7, true));

    [Fact]
    public async Task A_reading_names_what_it_could_not_read_instead_of_filling_it_in()
    {
        var catalog = new Catalog(Digest);
        var service = new BenchmarkHostService(catalog, new Version("0.5.4"));

        var readback = await service.ReadAsync(Model, new BenchmarkHostStatement(null, null, null),
            TestContext.Current.CancellationToken);

        // Node and the GPU cannot be seen from inside the application, and the owner stated neither, so
        // the Node version comes back unread rather than as an empty string that looks like an answer.
        Assert.Contains(BenchmarkPreflightComposer.Node, readback.Unread);
        Assert.Null(readback.NodeVersion);
        Assert.False(readback.GpuPresent);

        // What it can see, it saw: its own runtime, the local server's version, the model's digest and
        // this process's view of the machine.
        Assert.DoesNotContain(BenchmarkPreflightComposer.Dotnet, readback.Unread);
        Assert.DoesNotContain(BenchmarkPreflightComposer.Ollama, readback.Unread);
        Assert.Equal("0.5.4", readback.OllamaVersion);
        Assert.Equal(Digest, readback.InstalledModelDigest);
        Assert.Equal(Model, Assert.Single(catalog.Asked));
        Assert.True(readback.LogicalCores > 0);
        Assert.True(readback.MemoryMegabytes > 0);
    }

    [Fact]
    public async Task What_the_owner_stated_fills_only_what_could_not_be_seen()
    {
        var service = new BenchmarkHostService(new Catalog(Digest), new Version("0.5.4"));

        var readback = await service.ReadAsync(Model,
            new BenchmarkHostStatement("A stated processor", "22.11.0", true),
            TestContext.Current.CancellationToken);

        Assert.Equal("22.11.0", readback.NodeVersion);
        Assert.True(readback.GpuPresent);
        Assert.Empty(readback.Unread);

        // The statement does not overwrite an observation: where the platform names the processor, that
        // name is used, and the stated one only stands in where it does not.
        var observed = BenchmarkPreflightComposer.ProcessorName(Environment.GetEnvironmentVariable);
        Assert.Equal(observed ?? "A stated processor", readback.Cpu);
    }

    [Fact]
    public async Task A_host_the_local_server_did_not_answer_for_composes_a_preflight_that_blocks()
    {
        var cohort = Cohort();
        var plan = Plan(cohort);
        var service = new BenchmarkHostService(new Catalog(digest: null), new Version(null));

        var readback = await service.ReadAsync(Model, new BenchmarkHostStatement(null, "22.11.0", false),
            TestContext.Current.CancellationToken);
        var preflight = BenchmarkPreflightComposer.Compose(HexId.New(), BenchmarkEvidenceKind.ActualModel,
            readback, cohort, plan, roundCaptureQualified: true, generatedExecutionEnabled: false,
            holdoutUntouched: true, Read);

        // Neither the server's version nor the model's digest could be read, and the preflight says so
        // by blocking rather than by composing a host that looks read.
        Assert.Contains(BenchmarkPreflightComposer.Ollama, readback.Unread);
        Assert.Contains(BenchmarkPreflightComposer.Model, readback.Unread);
        var readiness = preflight.Readiness(cohort, plan, authorization: null);
        Assert.False(readiness.MayBegin);
        Assert.Contains(BenchmarkPreflight.NotRead, readiness.Blocked);
        Assert.Contains(BenchmarkPreflight.NotPinnedModel, readiness.Blocked);
    }

    [Fact]
    public async Task A_complete_reading_composes_the_preflight_the_caps_and_the_runtime()
    {
        var cohort = Cohort();
        var plan = Plan(cohort);
        var service = new BenchmarkHostService(new Catalog(Digest), new Version("0.5.4"));

        var readback = await service.ReadAsync(Model,
            new BenchmarkHostStatement("A stated processor", "22.11.0", true),
            TestContext.Current.CancellationToken);
        var preflight = BenchmarkPreflightComposer.Compose(HexId.New(), BenchmarkEvidenceKind.ActualModel,
            readback, cohort, plan, roundCaptureQualified: true, generatedExecutionEnabled: false,
            holdoutUntouched: true, Read);

        // The caps come from the cohort, so a composed preflight cannot record a wider one, and the
        // only thing left between this and trials is the owner's phrase.
        Assert.Equal(cohort.TokenCeiling, preflight.TokenCeiling);
        Assert.Equal(cohort.RepairAttemptCeiling, preflight.RepairAttemptCeiling);
        Assert.Equal([BenchmarkPreflight.NotAuthorized],
            preflight.Readiness(cohort, plan, authorization: null).Blocked);

        // And the runtime the plan would be pinned to is this host's.
        Assert.Equal(preflight.RuntimeDigest(), Plan(cohort, preflight).Parameters.RuntimeDigest);
    }

    [Fact]
    public async Task A_composition_with_no_version_reader_reads_no_version_rather_than_failing()
    {
        // The reader is registered with the initial-engineering protocol authority, so a host that does
        // not compose that has none. Reading this host still works and the version comes back unread.
        var service = new BenchmarkHostService(new Catalog(Digest));

        var readback = await service.ReadAsync(Model, new BenchmarkHostStatement(null, "22.11.0", false),
            TestContext.Current.CancellationToken);

        Assert.Null(readback.OllamaVersion);
        Assert.Contains(BenchmarkPreflightComposer.Ollama, readback.Unread);
        Assert.Equal(Digest, readback.InstalledModelDigest);
    }

    [Theory]
    [InlineData(".NET 10.0.100", "10.0.100")]
    [InlineData(".NET 10.0.0-preview.3", "10.0.0-preview.3")]
    [InlineData(".NET Framework 4.8.1", null)]
    [InlineData("Mono 6.12", null)]
    [InlineData("", null)]
    public void The_runtime_description_is_read_or_refused_and_never_guessed(string description, string? expected)
        => Assert.Equal(expected, BenchmarkPreflightComposer.DotnetVersion(description));
}
