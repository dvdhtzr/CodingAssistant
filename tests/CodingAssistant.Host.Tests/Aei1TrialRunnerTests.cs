using System.Globalization;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Benchmark;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure;
using CodingAssistant.Infrastructure.Ollama;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// The AEI-1 trials on the owner's host, against the pinned model. Explicit owner-local only: it skips
/// unless the owner sets its variables, so an ordinary validation run never starts it.
///
/// It refuses far more readily than it runs. The owner's phrase has to exist and has to have been
/// granted before this reads the host; the preflight has to allow the trials; and a case the harness
/// cannot start faithfully is recorded as not run rather than run against the wrong thing. Nothing here
/// judges a trial, and nothing here can produce the phrase.
/// </summary>
public sealed class Aei1TrialRunnerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Aei1_trials_on_the_owner_host()
    {
        if (Environment.GetEnvironmentVariable("CA_AEI1_TRIALS") != "1")
        {
            Assert.Skip("Explicit owner-local AEI-1 trials only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var model = Required("CA_AEI1_MODEL");
        var report = Path.GetFullPath(Required("CA_AEI1_REPORT"));
        var confirmation = Required("CA_AEI1_CONFIRMATION");
        var granted = DateTimeOffset.Parse(Required("CA_AEI1_AUTHORIZED_UTC"), CultureInfo.InvariantCulture);

        // The plan's own identity includes the runtime, which is not known until the host is read, so
        // the schedule is read twice: once for the order, which the runtime does not move, and again
        // once the reading has given the runtime its digest.
        var provisional = Aei1Schedule.Read(Sha256Hex.Of("unread runtime").Value);
        var catalog = new OllamaModelCatalog();
        using var host = new TestHost
        {
            ObservatoryEnabled = true,
            ProtectedCaptureEnabled = true,
            QualificationNormalLogging = true,
            QualificationServices = services =>
            {
                // The benchmark model is the model for every role the product may call. Keep this
                // explicit so changing CA_AEI1_MODEL cannot accidentally preflight one model while
                // the trial host runs another.
                var defaults = (ModelDefaults)services.Last(d => d.ServiceType == typeof(ModelDefaults)).ImplementationInstance!;
                defaults.Interview = model;
                defaults.Coder = model;
                defaults.Reviewer = model;
                defaults.Qa = model;
                defaults.ProductOwner = model;
                defaults.SolutionArchitect = model;
                defaults.TechnicalLead = model;
                defaults.SoftwareEngineer = model;
                defaults.LeadSoftwareEngineer = model;
                defaults.QaEngineer = model;

                // TestHost normally supplies scripted chat and a fixed catalog. Trials must use the
                // already-qualified loopback transport and the real installed-model readback.
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<ILocalOllamaVersion>(catalog);
                services.AddSingleton<IChatClientFactory>(provider => new OllamaChatClientFactory(
                    provider.GetRequiredService<ILoggerFactory>(),
                    options: new OllamaTransportOptions { RequestTimeout = TimeSpan.FromMinutes(45) }));
            },
        };
        _ = host.Services; // Start the disposable host and initialize its prepared v2 database first.
        await InfrastructureServices.InitializeObservatoryKeyAsync(host.DataDirectory, Token);
        var readback = await new BenchmarkHostService(host.Services.GetRequiredService<IModelCatalog>(),
            host.Services.GetService<ILocalOllamaVersion>())
            .ReadAsync(model, new BenchmarkHostStatement(Environment.GetEnvironmentVariable("CA_AEI1_CPU"),
                Environment.GetEnvironmentVariable("CA_AEI1_NODE"),
                Environment.GetEnvironmentVariable("CA_AEI1_GPU") == "1"), Token);
        var readUtc = DateTimeOffset.UtcNow;

        var preflight = BenchmarkPreflightComposer.Compose(HexId.New(), BenchmarkEvidenceKind.ActualModel,
            readback, provisional.Cohort, provisional.Plan, roundCaptureQualified: true,
            generatedExecutionEnabled: false, holdoutUntouched: true, readUtc);
        var authorization = new BenchmarkAuthorization(HexId.New(), provisional.Cohort.Digest(),
            BenchmarkPreflight.Order(provisional.Plan), provisional.Cohort.ModelDigest, granted);

        // The phrase is the owner's, over this exact cohort. A phrase for another cohort is not a weaker
        // authorization for this one; it authorizes nothing here.
        Assert.Equal(authorization.Confirmation(), confirmation);
        Assert.True(granted <= readUtc,
            "The authorization has to exist before the readback that reports on it, not be written to fit what it found.");

        var readiness = preflight.Readiness(provisional.Cohort, provisional.Plan, authorization);
        var schedule = Aei1Schedule.Read(preflight.RuntimeDigest());
        var ledger = new Aei1Ledger(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-AEI1-Trials", schedule.Cohort.Digest(), "ledger.json"), schedule.Cohort.Digest());

        var facts = new Dictionary<string, object?>
        {
            ["cohortSha256"] = schedule.Cohort.Digest(),
            ["revision"] = schedule.Cohort.Revision,
            ["runtimeDigest"] = preflight.RuntimeDigest(),
            ["mayBegin"] = readiness.MayBegin,
            ["blocked"] = readiness.Blocked,
            ["hostUnread"] = readback.Unread,
            ["trialsRun"] = 0,
            ["trialsNotRun"] = 0,
            ["generatedSourceExecuted"] = false,
            ["executionEnabled"] = false,
            ["markerEarned"] = false,
        };
        Save();

        // A refusal is a result, not a skip: it is written down with its reasons, and the owner can see
        // exactly which of them still stand.
        Assert.True(readiness.MayBegin, "Trials refused: " + string.Join("; ", readiness.Blocked));

        var driver = new Aei1TrialDriver(host, schedule, schedule.Cohort.ModelDigest);
        var notRun = new List<object>();
        foreach (var slot in schedule.Plan.Trials)
        {
            if (ledger.Has(slot.Order))
            {
                continue;
            }

            var outcome = await driver.RunAsync(slot, Token);
            if (outcome.Run is { } run)
            {
                ledger.Record(run);
            }
            else
            {
                notRun.Add(new { slot.Order, slot.CaseId, slot.Arm, reason = outcome.NotRun });
            }

            facts["trialsRun"] = ledger.Finished.Count;
            facts["trialsNotRun"] = notRun.Count;
            facts["notRun"] = notRun;
            Save();
        }

        var composed = BenchmarkReport.Compose(schedule.Cohort, schedule.Plan, [.. ledger.Finished], [],
            BenchmarkEvidenceKind.ActualModel, HexId.New());
        var state = BenchmarkMarker.Evaluate(schedule.Cohort, composed, reproduction: null, preregistration: null,
            readiness);
        facts["trialsRun"] = ledger.Finished.Count;
        facts["trialsNotRun"] = notRun.Count;
        facts["unavailableFigures"] = composed.UnavailableFigures;
        facts["pairsComplete"] = composed.Rollup.PairsComplete;
        facts["pairsIncomplete"] = composed.Rollup.PairsIncomplete;
        facts["markerEarned"] = state.Earned;
        facts["markerUnmet"] = state.Unmet;
        Save();

        // Every trial of the cohort, or none of this is a baseline. The report is written either way;
        // what it may not do is read as complete when trials are missing from it.
        Assert.Empty(notRun);
        Assert.Equal(schedule.Plan.Trials.Count, ledger.Finished.Count);

        void Save()
        {
            var directory = Path.GetDirectoryName(report);
            if (directory is { Length: > 0 })
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(report, JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException("Missing AEI-1 trial setting: " + name);
}
