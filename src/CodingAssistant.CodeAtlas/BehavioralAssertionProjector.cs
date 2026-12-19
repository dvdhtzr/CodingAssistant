using System.Text.RegularExpressions;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

/// <summary>Static projection of one exact bundled evaluator, not a general JavaScript interpreter.
/// Helper semantics and statement grammar are pinned by the LF-normalized evaluator digest.
/// Driver requirements are preconditions, never assertions that a driver was qualified or executed.</summary>
public sealed class BehavioralAssertionProjector : IBehavioralAssertionProjector
{
    public const string Version = "calculation-journal-assertions-v1";
    public const string EvaluatorSha256 = "5018a58d73561739f844da056f99b6d3fa197b8d106373be3db9c97f7f99c09a";

    public BehavioralAssertionProjection Project(string evaluatorSource)
    {
        if (evaluatorSource.Length is < 1 or > 32000 || Sha256Hex.Of(evaluatorSource).Value != EvaluatorSha256)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        return new(Version, EvaluatorSha256,
            EvaluationContractCoverage.Cases.Select(name => ProjectCase(name, evaluatorSource)).ToArray());
    }

    private static BehavioralAssertionCase ProjectCase(string name, string evaluatorSource)
    {
        var lines = evaluatorSource.Split('\n');
        var prefix = $"  checks.{name}=await runCase('{name}',";
        var matches = Enumerable.Range(0, lines.Length).Where(i => lines[i].StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        var start = matches[0];
        var end = Array.FindIndex(lines, start + 1, line => line == "  });");
        if (end <= start)
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        var steps = new List<BehavioralAssertionStep>();
        for (var i = start + 1; i < end; i++)
        {
            foreach (var part in lines[i].Trim().Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var line = i + 1;
                void Add(string kind, string target, string value) => steps.Add(new(new(kind, target, value), line));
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

                throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
            }
        }

        return new(name, start + 1, end + 1, steps.ToArray(),
            steps.Any(s => s.Operation.Kind == "InvokeTrustedRestart")
                ? ["FreshIsolatedSession", "NewBrowserProcessSamePrivateProfile"]
                : ["FreshIsolatedSession"]);
    }
}
