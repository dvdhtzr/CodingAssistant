using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // These criteria describe actual assertions in the reviewed evaluator, not generic calculator functionality.
    private static readonly ImplementationOutline QualifiedCalculatorOutline = new("Evaluate the specified Calculation Journal behaviors.",
        [
            new ImplementationWorkItem("arithmetic", "Arithmetic", "Support the specified calculator interactions.", [],
                ["Starting at 0, mouse buttons 2, Add, 3 and Equals display 5.",
                 "Starting at 0, keyboard input 12.5/2 followed by Enter displays 6.25.",
                 "Keyboard input 0.1+0.2 followed by Enter displays 0.3.",
                 "Typing 19 then Backspace displays 1; typing 2 displays 12. After Clear, 9/0 displays Cannot divide by zero; Clear displays 0 and 6/2 displays 3."]),
            new ImplementationWorkItem("history", "Calculation history", "Support the specified history interactions.", ["arithmetic"],
                ["After 8+2, Clear and Back recall display 10; after Clear and 7*3, History contains two entries and recalling 8 + 2 = 10 displays 10.",
                 "After 2+3 displays 5, reload the page; History contains one entry and recalling 2 + 3 = 5 displays 5.",
                 "After 2+3 displays 5, restart the browser with the same private profile; History contains one entry and recalling 2 + 3 = 5 displays 5."]),
        ],
        ["Use the independent fixed Calculation Journal evaluator."], []);

    private static readonly ImplementationOutline UncoveredCalculatorOutline = new("Evaluate a deliberately uncovered calculator export requirement.",
        [new ImplementationWorkItem("export", "CSV export", "Download the calculation history as a CSV file.", [],
            ["Export downloads a CSV file containing the exact history with correctly escaped fields."])],
        ["Require an independent CSV download and content check."], []);

    private sealed record QualificationJobEvidence(string JobState, string? ErrorCode, string ReviewState, bool Current,
        IReadOnlyList<BehavioralCriterionReceipt> Receipts);

    [Theory]
    [InlineData("not json", "InvalidJson")]
    [InlineData("""{"verdict":"PASS","rationale":"The assertion covers the criterion."}""", "VerdictEnum")]
    [InlineData("""{"verdict":"Addressed","rationale":"short"}""", "RationaleContract")]
    [InlineData("""{"verdict":"Addressed","rationale":"The assertion covers the criterion.","extra":true}""", "ObjectFields")]
    public void Behavioral_verdict_diagnostics_do_not_accept_invalid_answers(string answer, string expected)
    {
        Assert.Equal(expected, BehavioralReviewHandler.DescribeRejectedVerdict(answer));
        Assert.Throws<DomainException>(() => CodingAssistant.Application.Review.LineageRecheckProtocol.Parse(answer));
    }

    [Fact]
    public async Task Semantic_review_preserves_exact_evaluator_and_indexes_each_mapped_case()
    {
        var (project, run, _) = await SeedAsync(outline: QualifiedCalculatorOutline);
        var source = await ReadSourceAsync(project, run);
        var mappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var inspector = host.Services.GetRequiredService<IBehavioralContractInspector>();
        var input = inspector.Capture(source, new BehavioralReviewRequest(run, source.State.SourceFingerprint(),
            source.LineageSha256, mappings));
        Assert.Equal(input.EvaluatorSha256, Sha256Hex.Of(input.EvaluatorSource).Value);
        var lines = input.EvaluatorSource.Split('\n');
        foreach (var criterion in input.Criteria)
        {
            var evidence = BehavioralReviewHandler.CreateEvidence(criterion, input.EvaluatorSource);
            Assert.EndsWith(input.EvaluatorSource, evidence, StringComparison.Ordinal);
            Assert.Contains(JsonSerializer.Serialize(criterion), evidence, StringComparison.Ordinal);
            var name = Assert.Single(criterion.Cases);
            var line = Assert.Single(Enumerable.Range(0, lines.Length), i =>
                lines[i].TrimStart().StartsWith($"checks.{name}=await runCase('{name}',", StringComparison.Ordinal));
            Assert.Contains($"{name}: line {line + 1}", evidence, StringComparison.Ordinal);
        }

        var compound = Assert.Single(input.Criteria, c => c.Id == "history:1");
        var broken = input.EvaluatorSource.Replace("checks.back_and_history_recall=", "checks.unrecognized=", StringComparison.Ordinal);
        Assert.Throws<DomainException>(() => BehavioralReviewHandler.CreateEvidence(compound, broken));
    }

    [Fact]
    public void Actual_behavior_report_serializes_distinct_job_and_review_states()
    {
        var facts = new Dictionary<string, object?>
        {
            ["lastJob"] = new QualificationJobEvidence("Succeeded", null, "CoverageRefused", true, []),
        };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(facts));
        var job = document.RootElement.GetProperty("lastJob");
        Assert.Equal("Succeeded", job.GetProperty("JobState").GetString());
        Assert.Equal("CoverageRefused", job.GetProperty("ReviewState").GetString());
    }

    [Fact]
    public async Task Actual_local_QA_and_pinned_binder_qualify_semantic_coverage_without_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_ACTUAL_BEHAVIOR") != "1")
        {
            Assert.Skip("Explicit owner-local semantic and binder qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        var root = Required("CA_V8_REPO");
        var report = Required("CA_V8_REPORT");
        var commit = Required("CA_V8_COMMIT");
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["classification"] = "OWNER_LOCAL_SEMANTIC_AND_READ_ONLY_BINDER",
            ["commit"] = commit,
            ["model"] = defaults.Qa,
            ["stage"] = "Inventory",
            ["executionEnabled"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(90));
        var token = deadline.Token;
        var timer = Stopwatch.StartNew();
        async Task SaveEvidenceAsync()
        {
            facts["elapsedMs"] = timer.ElapsedMilliseconds;
            var temporary = report + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }),
                CancellationToken.None);
            File.Move(temporary, report, overwrite: true);
        }

        var failed = false;
        try
        {
            await SaveEvidenceAsync();
            var installed = await catalog.ListAsync(token);
            var digest = await catalog.DigestAsync(defaults.Qa, token);
            var server = await catalog.ReadAsync(token);
            facts["modelDigest"] = digest;
            facts["serverVersion"] = server;
            facts["rosterInstalled"] = new[] { defaults.Interview, defaults.Coder, defaults.Qa }
                .Distinct(StringComparer.Ordinal).ToDictionary(m => m, m => installed.Contains(m));
            Assert.Contains(defaults.Qa, installed);
            Assert.True(Sha256Hex.IsValid(digest));
            Assert.False(string.IsNullOrWhiteSpace(server));

            using var actual = new TestHost
            {
                QualificationNormalLogging = true,
                QualificationChatFactory = (_, loggers) => new ActualQaFactory(loggers, defaults.Qa),
                QualificationServices = services =>
                {
                    services.AddSingleton(defaults);
                    services.AddSingleton<IModelCatalog>(catalog);
                },
            };
            // Only source/plan fixture seeding is synthetic. Every behavioral reply is from actual loopback Ollama.
            var fixture = new VerificationScopeTests(actual);
            var services = actual.Services;
            var behavioral = services.GetRequiredService<BehavioralReviewService>();
            var reader = services.GetRequiredService<IEngineeringVerificationReader>();
            var jobs = services.GetRequiredService<JobRunner>();
            async Task<BehavioralReviewView> ReviewAsync(ProjectId project, string run, IReadOnlyList<BehavioralMapping> mappings)
            {
                var source = await reader.ReadAsync(project, run, token);
                var started = await behavioral.StartAsync(project, new(run, source.State.SourceFingerprint(), source.LineageSha256, mappings), token);
                facts["lastAdmittedJobId"] = started.Id;
                await SaveEvidenceAsync();
                var finished = await jobs.WaitAsync(JobId.Parse(started.Id), token);
                var review = await behavioral.GetAsync(project, started.Id, token);
                facts["lastJob"] = new QualificationJobEvidence(finished.State.ToString(), finished.ErrorCode,
                    review.State, review.Current, review.Receipts);
                await SaveEvidenceAsync();
                Assert.Equal(JobState.Succeeded, finished.State);
                Assert.True(review.Current);
                Assert.Equal(defaults.Qa, review.Binding.Model);
                Assert.Equal(digest, review.Binding.ModelDigest);
                Assert.False(review.ExecutionEnabled);
                Assert.False(review.Verified);
                Assert.Equal(mappings.Count, review.Receipts.Count);
                return review;
            }

            facts["stage"] = "NegativeSemanticControl";
            await SaveEvidenceAsync();
            var (negativeProject, negativeRun, _) = await fixture.SeedAsync(outline: UncoveredCalculatorOutline);
            var negative = await ReviewAsync(negativeProject, negativeRun, [new("export:1", EvaluationCases)]);
            facts["negative"] = new { negative.State, negative.Binding.EvaluatorSha256, negative.Receipts };
            await SaveEvidenceAsync();
            Assert.Equal("CoverageRefused", negative.State);
            Assert.NotEqual("Addressed", Assert.Single(negative.Receipts).Verdict);
            var store = services.GetRequiredService<IBehavioralReviewStore>();
            await Assert.ThrowsAsync<DomainException>(() =>
                store.RequireReviewedContractAsync(negativeProject, negativeRun, JobId.Parse(negative.Id), token));

            facts["stage"] = "PositiveSemanticControl";
            await SaveEvidenceAsync();
            var (project, run, _) = await fixture.SeedAsync(outline: QualifiedCalculatorOutline);
            var mappings = EvaluationCases.Select((name, index) =>
                new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
            var positive = await ReviewAsync(project, run, mappings);
            facts["positive"] = new { positive.State, positive.Binding.EvaluatorSha256, positive.Receipts };
            await SaveEvidenceAsync();
            Assert.Equal("Reviewed", positive.State);
            Assert.All(positive.Receipts, item => Assert.Equal("Addressed", item.Verdict));
            Assert.Equal(8, positive.Receipts.Count + negative.Receipts.Count);
            Assert.Equal(digest, await catalog.DigestAsync(defaults.Qa, token));

            facts["stage"] = "PinnedBinder";
            await SaveEvidenceAsync();
            string Hash(string path) => Sha256Hex.Of(File.ReadAllBytes(path)).Value;
            var receiptName = Required("CA_V8_RECEIPT_NAME");
            var pins = new NativeEvaluationBinderPins(root, Required("CA_V8_NODE"), Required("CA_V8_NODE_SHA256"),
                Required("CA_V8_DOCKER"), Required("CA_V8_DOCKER_SHA256"),
                EvaluationBinderPins.PilotFiles.ToDictionary(name => name, name => Hash(Path.Combine(root, name)), StringComparer.Ordinal),
                receiptName, Required("CA_V8_RECEIPT_SHA256"));
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var inspector = services.GetRequiredService<INativeEvaluationInspector>();
            var planning = services.GetRequiredService<INativeEvaluationPlanning>();
            var contractInspector = services.GetRequiredService<IBehavioralContractInspector>();
            using var session = await NativeEvaluationPlanningSession.OpenAsync(contexts, contractInspector, defaults,
                planning, inspector, TimeProvider.System, project, run, positive.Id, pins, services.GetRequiredService<IBehavioralAssertionProjector>(), token);
            Assert.Equal(positive.Binding.EvaluatorSha256, session.Identity.EvaluatorSha256);
            Assert.Equal(positive.Binding.ContractSha256, session.Identity.ContractSha256);
            var requestId = HexId.New();
            var staged = await session.StageAsync(session.Identity.ReviewSha256, requestId, token);
            Assert.Equal(staged.Id, (await session.StageAsync(session.Identity.ReviewSha256, requestId, token)).Id);
            await Assert.ThrowsAsync<DomainException>(() => session.AcknowledgeAsync(staged.Id, "REVIEW EVALUATION wrong", token));
            var acknowledged = await session.AcknowledgeAsync(staged.Id, "REVIEW EVALUATION " + session.Identity.ReviewSha256, token);
            Assert.Equal("Reviewed", acknowledged.State.ToString());
            var proposal = await session.ProposeAsync(staged.Id, HexId.New(), token);
            var transport = await session.CaptureTransportAsync(proposal.Id, token);
            Assert.Equal(session.Identity, transport.Identity);
            Assert.False(proposal.ExecutionEnabled);
            Assert.False(proposal.RuntimeQualified);
            Assert.False(proposal.Verified);
            await Assert.ThrowsAsync<DomainException>(() =>
                session.AuthorizeClosedAsync(proposal.Id, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256, token));
            facts["native"] = new
            {
                reviewState = acknowledged.State.ToString(),
                proposalState = proposal.State.ToString(),
                session.Identity.ReviewSha256,
                session.Identity.AdmissionSha256,
                session.Identity.EvaluatorSha256,
                executionEnabled = false,
                generatedSourceExecuted = false,
            };

            await SaveEvidenceAsync();
            var deliveryReader = services.GetRequiredService<IDeliveryEvidenceReader>();
            var before = await deliveryReader.ReadAsync(project, token);
            var preparation = Assert.IsType<DeliveryAcceptancePreparation>(before.AcceptancePreparation);
            var nativePlan = Assert.IsType<DeliveryNativePlan>(preparation.NativePlan);
            Assert.Equal(staged.Id, nativePlan.ReviewId);
            Assert.True(nativePlan.MatchesCurrentSavedSource);
            Assert.False(preparation.NativePlanRevalidated);
            Assert.False(preparation.ProductAcceptanceAvailable);

            // Revocation must invalidate a previously captured native preview inside its next ledger transaction.
            await behavioral.RevokeAsync(project, positive.Id, "REVOKE BEHAVIOR " + positive.BindingSha256, token);
            await Assert.ThrowsAsync<DomainException>(() => session.CaptureTransportAsync(proposal.Id, token));
            await using var db = await contexts.CreateDbContextAsync(token);
            Assert.Empty(await db.NativePilotAdmissions.ToListAsync(token));
            Assert.Empty(await db.NativeDispatchObligations.ToListAsync(token));
            var delivery = await services.GetRequiredService<IDeliveryEvidenceReader>().ReadAsync(project, token);
            Assert.False(delivery.Verified);
            Assert.False(delivery.DeliveryAllowed);
            Assert.False(delivery.ProductAccepted);
            Assert.False(delivery.AcceptancePreparation!.NativePlan!.MatchesCurrentSavedSource);
            facts["stage"] = "Complete";
            facts["passed"] = true;
        }
        catch (Exception error)
        {
            failed = true;
            facts["failureType"] = error.GetType().FullName;
            if (error is DomainException domain)
            {
                facts["failureCode"] = domain.Error.Code;
            }

            throw;
        }
        finally
        {
            try
            {
                await SaveEvidenceAsync();
            }
            catch (Exception reportError) when (failed)
            {
                // Never replace the original qualification exception with a report-writing failure.
                Console.Error.WriteLine("Qualification evidence write failed: " + reportError.GetType().Name);
            }
        }
    }

    private sealed class ActualQaFactory(ILoggerFactory logs, string qaModel) : IChatClientFactory
    {
        public IChatClient Create(string model, CodingAssistant.Application.Agents.AgentPurpose purpose)
        {
            if (model != qaModel || purpose != CodingAssistant.Application.Agents.AgentPurpose.BehavioralContractReview)
            {
                throw new InvalidOperationException("Unexpected actual inference role or model.");
            }

            return new OllamaChatClient(model, purpose, logs.CreateLogger<OllamaChatClient>());
        }
    }
}
