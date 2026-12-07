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
            ["lastJob"] = new { JobState = "Succeeded", ErrorCode = (string?)null, ReviewState = "CoverageRefused", Current = true, Receipts = Array.Empty<BehavioralCriterionReceipt>() },
        };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(facts));
        var job = document.RootElement.GetProperty("lastJob");
        Assert.Equal("Succeeded", job.GetProperty("JobState").GetString());
        Assert.Equal("CoverageRefused", job.GetProperty("ReviewState").GetString());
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
