using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed class ActualBehavioralQualificationTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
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
            ["lastJob"] = new
            {
                JobState = "Succeeded",
                ErrorCode = (string?)null,
                ReviewState = "CoverageRefused",
                Current = true,
                Receipts = Array.Empty<BehavioralCriterionReceipt>(),
            },
        };
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(facts));
        var job = document.RootElement.GetProperty("lastJob");
        Assert.Equal("Succeeded", job.GetProperty("JobState").GetString());
        Assert.Equal("CoverageRefused", job.GetProperty("ReviewState").GetString());
    }
}
