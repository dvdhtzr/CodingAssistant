using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Ollama;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class BehavioralSemanticDiagnosticTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    private sealed record SemanticDiagnosticCase(BehavioralCriterion Criterion, string ExpectedVerdict);

    // Diagnostic only: synthetic repository-owned criteria, actual evaluator, no approval or review receipt.
    [Fact]
    public async Task Diagnose_fixed_QA_history_coverage_on_synthetic_fixtures()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_SEMANTIC_DIAGNOSTIC") != "1")
        {
            Assert.Skip("Explicit synthetic fixture rationale diagnostic only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var report = Environment.GetEnvironmentVariable("CA_V8_SEMANTIC_REPORT")
            ?? throw new InvalidOperationException("Diagnostic output path missing.");
        var commit = Environment.GetEnvironmentVariable("CA_V8_COMMIT")
            ?? throw new InvalidOperationException("Commit missing.");
        var defaults = new ModelDefaults();
        // Only this disposable diagnostic invocation can select another fixed-roster model.
        var diagnosticModel = Environment.GetEnvironmentVariable("CA_V8_SEMANTIC_MODEL") ?? defaults.Qa;
        Assert.Contains(diagnosticModel, new[] { defaults.Qa, defaults.Interview, defaults.Coder });
        var catalog = new OllamaModelCatalog();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(20));
        var token = timeout.Token;
        var timer = Stopwatch.StartNew();
        var results = new List<object>();
        var facts = new Dictionary<string, object?>
        {
            ["classification"] = "SYNTHETIC_FIXTURE_DIAGNOSTIC_ONLY",
            ["completed"] = false,
            ["commit"] = commit,
            ["model"] = diagnosticModel,
            ["executionEnabled"] = false,
            ["qualificationPassed"] = false,
            ["results"] = results,
        };
        async Task SaveAsync()
        {
            facts["elapsedMs"] = timer.ElapsedMilliseconds;
            await File.WriteAllTextAsync(report + ".tmp",
                JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
        }

        try
        {
            await SaveAsync();
            Assert.Contains(diagnosticModel, await catalog.ListAsync(token));
            var digest = await catalog.DigestAsync(diagnosticModel, token);
            Assert.True(Sha256Hex.IsValid(digest));
            facts["modelDigest"] = digest;
            facts["serverVersion"] = await catalog.ReadAsync(token);
            using var actual = new TestHost
            {
                QualificationChatFactory = (_, loggers) => new ActualQaFactory(loggers, diagnosticModel),
                QualificationServices = services =>
                {
                    services.AddSingleton(defaults);
                    services.AddSingleton<IModelCatalog>(catalog);
                },
            };
            var fixture = new BehavioralSemanticDiagnosticTests(actual);
            var (project, run, _) = await fixture.SeedAsync(outline: QualifiedCalculatorOutline);
            var services = actual.Services;
            var reader = services.GetRequiredService<IEngineeringVerificationReader>();
            var source = await reader.ReadAsync(project, run, token);
            var mappings = EvaluationCases.Select((name, index) =>
                new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
            var inspector = services.GetRequiredService<IBehavioralContractInspector>();
            var input = inspector.Capture(source, new(run, source.State.SourceFingerprint(), source.LineageSha256, mappings));
            var compound = Assert.Single(input.Criteria, c => c.Id == "history:1");
            facts["evaluatorSha256"] = input.EvaluatorSha256;
            facts["policySha256"] = Sha256Hex.Of(BehavioralReviewHandler.Policy).Value;
            facts["evidenceMode"] = "TypedAssertionProjection";
            var cases = input.Criteria.Select(c => new SemanticDiagnosticCase(c, "Addressed")).Concat(new SemanticDiagnosticCase[]
            {
                new(new("diagnostic:back", "After 8+2, Clear and Back recall display 10.", compound.Cases), "Addressed"),
                new(new("diagnostic:count", "After 8+2, Clear, Back recall, Clear and 7*3, History contains two entries.", compound.Cases), "Addressed"),
                new(new("diagnostic:entry", "After 8+2, Clear, Back recall, Clear, 7*3 and opening History, recalling the entry 8 + 2 = 10 displays 10.", compound.Cases), "Addressed"),
                new(new("diagnostic:wrong-count", "After 8+2, Clear, Back recall, Clear and 7*3, History contains three entries.", compound.Cases), "NotAddressed"),
                new(new("diagnostic:wrong-button-label", "After 8+2 and Clear, the Back recall button has accessible name 10.", compound.Cases), "NotAddressed"),
                new(new("diagnostic:wrong-result", "After 8+2, Clear and Back recall, the calculator output display is 11.", compound.Cases), "NotAddressed"),
                new(new("diagnostic:csv", "Export downloads a CSV file containing the exact history with correctly escaped fields.", EvaluationCases), "NotAddressed"),
            }).ToArray();

            var invoker = services.GetRequiredService<IReceiptBoundAgentInvoker>();
            foreach (var item in cases)
            {
                facts["currentCriterion"] = item.Criterion.Id;
                await SaveAsync();
                var evidence = StructuredSemanticEvidence(item.Criterion, input.EvaluatorSource);
                var reference = "behavioral-diagnostic:" + CanonicalJson.Hash(new { run, item.Criterion.Id }).Value;
                var call = new AgentCall(project, AgentRole.QaEngineer, AgentPurpose.BehavioralContractReview, diagnosticModel,
                    reference, source.State.SourceFingerprint(), BehavioralReviewHandler.Policy,
                    [new AgentMessage(AgentSpeaker.User, evidence)]);
                var round = Stopwatch.StartNew();
                try
                {
                    var reply = await invoker.InvokeBoundAsync(call, digest!, token);
                    var verdict = LineageRecheckProtocol.Parse(reply.Text);
                    results.Add(new
                    {
                        criterionId = item.Criterion.Id,
                        criterion = item.Criterion.Text,
                        expectedVerdict = item.ExpectedVerdict,
                        evidenceSha256 = Sha256Hex.Of(evidence).Value,
                        verdict = verdict.Verdict,
                        rationale = verdict.Rationale,
                        matchesExpected = verdict.Verdict == item.ExpectedVerdict,
                        reply.LeaseId,
                        reply.ResponseSha256,
                        reply.ModelDigest,
                        elapsedMs = round.ElapsedMilliseconds,
                    });
                }
                catch (DomainException error)
                {
                    // Record failures without retrying or changing the next diagnostic prompt.
                    results.Add(new
                    {
                        criterionId = item.Criterion.Id,
                        criterion = item.Criterion.Text,
                        expectedVerdict = item.ExpectedVerdict,
                        errorCode = error.Error.Code,
                        elapsedMs = round.ElapsedMilliseconds,
                    });
                }

                await SaveAsync();
                Assert.Equal(digest, await catalog.DigestAsync(diagnosticModel, token));
            }

            facts["completed"] = true;
        }
        catch (Exception error)
        {
            facts["failureType"] = error.GetType().FullName;
            throw;
        }
        finally
        {
            await SaveAsync();
        }
    }
}
