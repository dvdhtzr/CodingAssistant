using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // Diagnostic candidate only. No production review binding or approved contract is created.
    // The exact known evaluator is required; this is not a general JavaScript parser.
    private const string DiagnosticEvaluatorSha256 = "5018a58d73561739f844da056f99b6d3fa197b8d106373be3db9c97f7f99c09a";

    private static string FocusedSemanticEvidence(BehavioralCriterion criterion, string evaluatorSource)
    {
        if (Sha256Hex.Of(evaluatorSource).Value != DiagnosticEvaluatorSha256)
        {
            throw new InvalidOperationException("Diagnostic evaluator changed; review the experiment before proceeding.");
        }

        var lines = evaluatorSource.Split('\n');
        var firstCase = Array.FindIndex(lines, line => line.StartsWith("  checks.", StringComparison.Ordinal));
        if (firstCase < 1 || criterion.Cases.Count == 0)
        {
            throw new InvalidOperationException("Missing diagnostic case evidence.");
        }

        var excerpts = new List<string>();
        foreach (var name in criterion.Cases)
        {
            var prefix = $"  checks.{name}=await runCase('{name}',";
            var start = Assert.Single(Enumerable.Range(0, lines.Length), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
            var end = Array.FindIndex(lines, start + 1, line => line == "  });");
            Assert.True(end > start);
            Assert.DoesNotContain(lines[(start + 1)..end], line => line.StartsWith("  checks.", StringComparison.Ordinal));
            excerpts.Add($"CASE {name}, original lines {start + 1}-{end + 1}:\n" + string.Join("\n", lines[start..(end + 1)]));
        }

        return "APPROVED CRITERION AND MAPPING (JSON data):\n" + JsonSerializer.Serialize(criterion) +
            "\n\nTRUSTED EVALUATOR PREAMBLE AND SHARED HELPERS (verbatim):\n" +
            string.Join("\n", lines[..firstCase]) +
            "\n\nMAPPED CASES (verbatim source excerpts, unrelated case bodies omitted):\n" +
            string.Join("\n\n", excerpts);
    }
}
