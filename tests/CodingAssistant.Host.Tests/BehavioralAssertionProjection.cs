using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // Prototype only: no production admission, no JavaScript execution, no inferred verdicts.
    // The known evaluator hash pins the helper semantics and accepted statement grammar.
    private sealed record AssertionStep(string Kind, string Target, string Value, int SourceLine);
    private sealed record AssertionCase(string Name, IReadOnlyList<AssertionStep> Steps);

    private static AssertionCase ProjectAssertions(string name, string evaluatorSource)
    {
        if (Sha256Hex.Of(evaluatorSource).Value != DiagnosticEvaluatorSha256)
        {
            throw new InvalidOperationException("Unrecognized evaluator identity.");
        }

        var lines = evaluatorSource.Split('\n');
        var prefix = $"  checks.{name}=await runCase('{name}',";
        var start = Assert.Single(Enumerable.Range(0, lines.Length), i => lines[i].StartsWith(prefix, StringComparison.Ordinal));
        var end = Array.FindIndex(lines, start + 1, line => line == "  });");
        Assert.True(end > start);
        var steps = new List<AssertionStep>();
        for (var i = start + 1; i < end; i++)
        {
            foreach (var part in lines[i].Trim().Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var line = i + 1;
                void Add(string kind, string target, string value) => steps.Add(new(kind, target, value, line));
                Match MatchPart(string pattern) => Regex.Match(part, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                var match = MatchPart(@"^await type\((p|reopened),'([^']+)'\)$");
                if (match.Success)
                {
                    Add("KeyboardType", match.Groups[1].Value, match.Groups[2].Value);
                    Add("KeyboardPress", match.Groups[1].Value, "Enter");
                    continue;
                }

                match = MatchPart(@"^await (p|reopened)\.keyboard\.(type|press)\('([^']+)'\)$");
                if (match.Success)
                {
                    Add(match.Groups[2].Value == "type" ? "KeyboardType" : "KeyboardPress", match.Groups[1].Value, match.Groups[3].Value);
                    continue;
                }

                match = MatchPart(@"^await (click|recall)\((p|reopened),'([^']+)'\)$");
                if (match.Success)
                {
                    Add(match.Groups[1].Value == "click" ? "ClickExactButton" : "ClickExactHistoryButton",
                        match.Groups[2].Value, match.Groups[3].Value);
                    continue;
                }

                if (part == "for(const key of ['2','Add','3','Equals'])await click(p,key)")
                {
                    foreach (var key in new[] { "2", "Add", "3", "Equals" })
                    {
                        Add("ClickExactButton", "p", key);
                    }

                    continue;
                }

                match = MatchPart(@"^(if\(await result\((p|reopened)\)!=='([^']+)'\)return false|return await result\((p|reopened)\)==='([^']+)')$");
                if (match.Success)
                {
                    var guard = match.Groups[2].Success;
                    Add("RequireDisplayEquals", match.Groups[guard ? 2 : 4].Value, match.Groups[guard ? 3 : 5].Value);
                    continue;
                }

                match = MatchPart(@"^if\(await count\((p|reopened)\)!==([0-9]+)\)return false$");
                if (match.Success)
                {
                    Add("RequireHistoryItemCountEquals", match.Groups[1].Value, match.Groups[2].Value);
                    continue;
                }

                if (part == "if(await result(p)!=='5'||typeof s.restart!=='function')return false")
                {
                    Add("RequireDisplayEquals", "p", "5");
                    Add("RequireRestartFunction", "s", "function");
                    continue;
                }

                if (part == "await p.reload()")
                {
                    Add("ReloadPage", "p", "");
                    continue;
                }

                if (part == "const reopened=await s.restart()")
                {
                    Add("InvokeTrustedRestart", "s", "reopened");
                    continue;
                }

                throw new InvalidOperationException($"Unsupported pinned evaluator statement at line {line}.");
            }
        }

        return new(name, steps);
    }

    private static string StructuredSemanticEvidence(BehavioralCriterion criterion, string evaluatorSource)
    {
        var cases = criterion.Cases.Select(name => ProjectAssertions(name, evaluatorSource)).ToArray();
        return "APPROVED CRITERION AND MAPPING (JSON data):\n" + JsonSerializer.Serialize(criterion) +
            "\n\nSTATIC ASSERTION PROJECTION (ordered actions and required comparisons; not execution results):\n" +
            "p is the current page. reopened is the page returned by the trusted restart function. " +
            "RequireDisplayEquals reads output#display trimmed text. RequireHistoryItemCountEquals counts li elements in the Calculation history region. " +
            "ClickExactButton uses an exact accessible button name; ClickExactHistoryButton uses the exact accessible button name inside the history region. " +
            "The trusted driver contract requires restart to create a new browser process with the same private profile; this is a driver precondition, not an observed result.\n" +
            JsonSerializer.Serialize(cases, new JsonSerializerOptions { WriteIndented = true }) +
            "\n\nSOURCE CROSS-REFERENCE:\n" + FocusedSemanticEvidence(criterion, evaluatorSource);
    }

    // A deterministic comparison for explicitly typed, ordered steps. It does not interpret prose.
    private static bool ContainsExactSequence(AssertionCase actual, params (string Kind, string Target, string Value)[] required)
    {
        if (required.Length == 0 || required.Length > actual.Steps.Count)
        {
            return false;
        }

        return Enumerable.Range(0, actual.Steps.Count - required.Length + 1).Any(start =>
            required.Select((step, offset) => (step, actual: actual.Steps[start + offset]))
                .All(pair => pair.step == (pair.actual.Kind, pair.actual.Target, pair.actual.Value)));
    }
}
