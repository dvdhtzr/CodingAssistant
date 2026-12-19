using System.Net;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static D9SuccessorBinding D9FixtureBinding()
    {
        var prior = D7FixtureBinding();
        var pins = prior.Preparation.ModelPins.EnumerateObject()
            .ToDictionary(item => item.Name, item => item.Value.Clone(), StringComparer.Ordinal);
        pins["serverVersion"] = JsonSerializer.SerializeToElement(D8ServerVersion);
        prior = prior with
        {
            Commit = D8Commit,
            Preparation = prior.Preparation with { ModelPins = JsonSerializer.SerializeToElement(pins) },
        };
        var hash = new string('d', 64);
        return new D9SuccessorBinding(D9Version, new string('e', 40), prior, hash, hash, hash, hash,
            new D9ZeroEvidence(prior.Preparation.Scenarios.Select(item => item.RequestId).ToArray(), 0, 0, 0, 0, 0),
            D8ServerVersion, D9ServerVersion, 1, D9ModelPins(prior.Preparation.ModelPins));
    }

    private static JsonElement D9Element(D9SuccessorBinding binding) =>
        JsonSerializer.SerializeToElement(binding, CandidatePreparationJson);

    private static Task ClaimD9FixtureAsync(D7CommissionLedger ledger, D9SuccessorBinding binding,
        Func<Task>? preflight = null, CancellationToken cancellation = default) =>
        ledger.ClaimSuccessorAsync(D9Element(binding), binding.Digest(), binding.Confirmation(),
            preflight ?? (() => Task.CompletedTask), cancellation);

    [Fact]
    public void Environmental_successor_changes_only_server_version_and_keeps_original_budget()
    {
        var successor = D9FixtureBinding();
        var original = successor.Prior.Preparation;
        var effective = successor.Effective().Preparation;
        RequireD9Binding(successor, successor.Effective());
        Assert.Equal(D8ServerVersion, Field(original.ModelPins, "serverVersion"));
        Assert.Equal(D9ServerVersion, Field(effective.ModelPins, "serverVersion"));
        Assert.Equal(CanonicalJson.Hash(original), CanonicalJson.Hash(effective with { ModelPins = original.ModelPins }));
        Assert.Equal(1, effective.MaximumInitialGenerationsPerScenario);
        Assert.Equal(2, effective.MaximumActualGenerations);
        Assert.Equal(3, effective.MaximumModelAttemptsPerTask);
        Assert.Equal(0, effective.MaximumRepairAdmissions);
        Assert.Equal(1, successor.MaximumSuccessorAttempts);
        Assert.NotEqual(successor.Prior.Digest(), successor.Digest());
        Assert.NotEqual(successor.Prior.Confirmation(), successor.Confirmation());
        Assert.Equal(D9LedgerPath(Path.Combine("root", "old")), D9LedgerPath(Path.Combine("root", "another")));
    }

    [Fact]
    public async Task Environmental_successor_claim_checks_preflight_before_consumption_and_refuses_replay()
    {
        var successor = D9FixtureBinding();
        var effective = successor.Effective();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d9-" + HexId.New());
        var ledger = new D7CommissionLedger(directory, effective, successor);
        try
        {
            var called = 0;
            Task Preflight()
            {
                Assert.False(ledger.Consumed);
                called++;
                return Task.CompletedTask;
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.ClaimSuccessorAsync(D9Element(successor),
                successor.Digest(), successor.Prior.Confirmation(), Preflight, Token));
            Assert.Equal(0, called);
            Assert.False(ledger.Consumed);
            Assert.Throws<InvalidOperationException>(() => ledger.Claim(D7Element(effective), effective.Digest(), effective.Confirmation()));
            foreach (var changed in new[]
            {
                successor with { MaximumSuccessorAttempts = 2 },
                successor with { PreviousServerVersion = D9ServerVersion },
                successor with { SuccessorServerVersion = "0.40.22" },
                successor with { FailedReportSha256 = new string('a', 64) },
                successor with { D7PreviewSha256 = new string('b', 64) },
                successor with { ZeroEvidence = successor.ZeroEvidence with { InferenceLeases = 1 } },
                successor with { EffectiveModelPins = successor.Prior.Preparation.ModelPins },
                successor with { Prior = successor.Prior with { Preparation = effective.Preparation } },
            })
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => ClaimD9FixtureAsync(ledger, changed, Preflight, Token));
                Assert.False(ledger.Consumed);
            }

            await Assert.ThrowsAsync<IOException>(() => ClaimD9FixtureAsync(ledger, successor,
                () => throw new IOException("Metadata preflight failed."), Token));
            Assert.False(ledger.Consumed);
            using var interrupted = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ClaimD9FixtureAsync(ledger, successor,
                () =>
                {
                    interrupted.Cancel();
                    return Task.CompletedTask;
                }, interrupted.Token));
            Assert.False(ledger.Consumed);
            await ClaimD9FixtureAsync(ledger, successor, Preflight, Token);
            Assert.Equal(1, called);
            Assert.True(ledger.Consumed);
            Assert.Equal(successor.Digest(), ledger.AuthorityDigest);
            var reopened = new D7CommissionLedger(directory, effective, successor);
            await Assert.ThrowsAsync<IOException>(() => ClaimD9FixtureAsync(reopened, successor, Preflight, Token));
            Assert.Equal(1, called);
            Assert.Throws<InvalidOperationException>(() => reopened.WriteOnce("replay", new { }));
            File.AppendAllText(Path.Combine(directory, "commission.claim"), " ");
            Assert.Throws<InvalidOperationException>(() => ledger.WriteOnce("tampered", new { }));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Environmental_successor_torn_claim_consumes_the_only_attempt()
    {
        var successor = D9FixtureBinding();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d9-" + HexId.New());
        PrivateDataDirectory.Ensure(directory);
        try
        {
            var claim = Path.Combine(directory, "commission.claim");
            File.WriteAllBytes(claim, []);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(claim, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var ledger = new D7CommissionLedger(directory, successor.Effective(), successor);
            Assert.True(ledger.Consumed);
            await Assert.ThrowsAsync<IOException>(() => ClaimD9FixtureAsync(ledger, successor,
                () => throw new InvalidOperationException("Replay must refuse before preflight."), Token));
            Assert.Equal(0, new FileInfo(claim).Length);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class D9MetadataHandler(string version, string secondVersion, string tags) : HttpMessageHandler
    {
        internal List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            var uri = request.RequestUri ?? throw new InvalidOperationException("Missing metadata URI.");
            Assert.Equal("127.0.0.1", uri.Host);
            Assert.Equal(11434, uri.Port);
            var path = uri.AbsolutePath;
            Paths.Add(path);
            var json = path switch
            {
                "/api/version" => JsonSerializer.Serialize(new { version = Paths.Count(item => item == path) == 1 ? version : secondVersion }),
                "/api/tags" => tags,
                _ => throw new InvalidOperationException("Inference and all non-metadata endpoints are forbidden."),
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("old-version")]
    [InlineData("other-version")]
    [InlineData("drift")]
    [InlineData("digest")]
    [InlineData("assignment")]
    [InlineData("missing")]
    public async Task Environmental_successor_preflight_is_metadata_only_and_exact(string control)
    {
        var defaults = new ModelDefaults();
        string Digest(string model) => Sha256Hex.Of("digest:" + model).Value;
        var names = new[] { defaults.Coder, defaults.Qa, defaults.Reviewer }.Distinct(StringComparer.Ordinal).ToArray();
        var tags = JsonSerializer.Serialize(new
        {
            models = names.Where(model => control != "missing" || model != defaults.Coder)
                .Select(model => new
                {
                    name = model,
                    size = 1L,
                    digest = control == "digest" && model == defaults.Coder ? new string('a', 64) : Digest(model),
                }).ToArray(),
        });
        var pins = JsonSerializer.SerializeToElement(new
        {
            serverVersion = D9ServerVersion,
            coder = control == "assignment" ? "wrong:1b" : defaults.Coder,
            coderDigest = Digest(defaults.Coder),
            qa = defaults.Qa,
            qaDigest = Digest(defaults.Qa),
            reviewer = defaults.Reviewer,
            reviewerDigest = Digest(defaults.Reviewer),
        });
        using var handler = new D9MetadataHandler(control == "old-version" ? D8ServerVersion :
            control == "other-version" ? "0.40.22" : D9ServerVersion,
            control == "drift" ? "0.40.22" : D9ServerVersion, tags);
        var catalog = new OllamaModelCatalog(handler);
        var error = await Record.ExceptionAsync(() => RequireCommissioningModelsAsync(pins, defaults, catalog, Token));
        if (control == "valid")
        {
            Assert.Null(error);
            Assert.Equal(new[] { "/api/version", "/api/tags", "/api/tags", "/api/tags", "/api/version" }, handler.Paths);
        }
        else
        {
            Assert.NotNull(error);
        }
    }

    [Fact]
    public async Task Environmental_successor_zero_readback_rejects_existing_bound_project()
    {
        var successor = D9FixtureBinding();
        using var local = TestHost.Open();
        var contexts = local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var before = await contexts.CreateDbContextAsync(Token))
        {
            var evidence = await CaptureD9ZeroAsync(before, successor.Prior, Token);
            Assert.Equal(CanonicalJson.Hash(successor.ZeroEvidence), CanonicalJson.Hash(evidence));
        }

        var positive = successor.Prior.Preparation.Scenarios[0];
        await CreateActualCandidatePlanAsync(local.Services, positive.Scenario, D7FixtureModel, Token,
            boundedRequestId: positive.RequestId, contractAware: true);
        await using var after = await contexts.CreateDbContextAsync(Token);
        Assert.NotNull(await Record.ExceptionAsync(() => CaptureD9ZeroAsync(after, successor.Prior, Token)));
        Assert.Empty(await after.EngineeringRuns.ToListAsync(Token));
        Assert.Empty(await after.InferenceLeases.ToListAsync(Token));
    }

    [Fact]
    public async Task Environmental_successor_historical_ledger_refuses_extra_and_tampered_evidence()
    {
        var successor = D9FixtureBinding();
        var prior = successor.Prior;
        var directory = Path.Combine(Path.GetTempPath(), "ca-d9-history-" + HexId.New());
        try
        {
            var writer = new BoundedCommissionLedger(directory);
            writer.WriteOnce("commission.claim", new { Binding = prior, Confirmation = prior.Confirmation() });
            writer.WriteOnce("validated-preview.json", new
            {
                ValidationSha256 = successor.D7ValidationSha256,
                PreviewSha256 = successor.D7PreviewSha256,
            });
            var original = await ReadD8LedgerAsync(directory, prior, successor.D7ValidationSha256, successor.D7PreviewSha256, Token);
            Assert.True(Sha256Hex.IsValid(original));
            await Assert.ThrowsAnyAsync<Exception>(() => ReadD8LedgerAsync(directory, prior,
                new string('a', 64), successor.D7PreviewSha256, Token));
            var extra = Path.Combine(directory, "positive.admission");
            writer.WriteOnce("positive.admission", new { });
            Assert.NotNull(await Record.ExceptionAsync(() => ReadD8LedgerAsync(directory, prior,
                successor.D7ValidationSha256, successor.D7PreviewSha256, Token)));
            File.Delete(extra);
            Assert.Equal(original, await ReadD8LedgerAsync(directory, prior, successor.D7ValidationSha256, successor.D7PreviewSha256, Token));
            File.AppendAllText(Path.Combine(directory, "commission.claim"), " ");
            Assert.NotEqual(original, await ReadD8LedgerAsync(directory, prior, successor.D7ValidationSha256, successor.D7PreviewSha256, Token));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("wrong-frame")]
    [InlineData("wrong-type")]
    [InlineData("inference")]
    [InlineData("execution")]
    [InlineData("not-consumed")]
    [InlineData("wrong-binding")]
    [InlineData("wrong-stage")]
    public void Environmental_successor_historical_failure_requires_exact_pre_inference_version_check(string control)
    {
        var prior = D9FixtureBinding().Prior;
        var report = JsonSerializer.SerializeToElement(new
        {
            commit = D8Commit,
            version = D7Version,
            phase = "Commission",
            stage = control == "wrong-stage" ? "ClaimConsumed" : "ModelPins",
            bindingSha256 = control == "wrong-binding" ? new string('a', 64) : prior.Digest(),
            binding = prior,
            confirmation = prior.Confirmation(),
            historicalEvidenceReadbackPassed = true,
            contractReviewPassed = true,
            cohortCommissioned = control != "not-consumed",
            generationAdmissionEnabled = true,
            passed = false,
            actualInferenceRequested = control == "inference",
            generatedSourceExecuted = control == "execution",
            executionEnabled = false,
            coverageApproved = false,
            runtimeQualified = false,
            productAccepted = false,
            failureType = control == "wrong-type" ? "System.IO.IOException" : "Xunit.Sdk.EqualException",
            failureSourceFrames = new[]
            {
                new { file = "ActualContractAwareCommissioningTests.cs", line = control == "wrong-frame" ? 270 : 271 },
            },
        }, CandidatePreparationJson);
        if (control == "valid")
        {
            RequireD8Failure(report, prior);
        }
        else
        {
            Assert.NotNull(Record.Exception(() => RequireD8Failure(report, prior)));
        }
    }

}
