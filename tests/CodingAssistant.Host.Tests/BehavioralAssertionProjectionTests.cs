using CodingAssistant.Application.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class BehavioralAssertionProjectionTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    [Fact]
    public async Task Typed_assertion_projection_preserves_exact_actions_values_and_order()
    {
        var (project, run, _) = await SeedAsync(outline: QualifiedCalculatorOutline);
        var source = await ReadSourceAsync(project, run);
        var mappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var input = host.Services.GetRequiredService<IBehavioralContractInspector>().Capture(source,
            new(run, source.State.SourceFingerprint(), source.LineageSha256, mappings));
        var projected = EvaluationCases.Select(name => ProjectAssertions(name, input.EvaluatorSource)).ToArray();
        Assert.Equal(new[] { 6, 4, 4, 14, 14, 8, 9 }, projected.Select(c => c.Steps.Count));
        var mouse = projected[0];
        Assert.True(ContainsExactSequence(mouse,
            ("RequireDisplayEquals", "p", "0"), ("ClickExactButton", "p", "2"),
            ("ClickExactButton", "p", "Add"), ("ClickExactButton", "p", "3"),
            ("ClickExactButton", "p", "Equals"), ("RequireDisplayEquals", "p", "5")));
        Assert.True(ContainsExactSequence(projected[2], ("KeyboardType", "p", "0.1+0.2"),
            ("KeyboardPress", "p", "Enter"), ("RequireDisplayEquals", "p", "0.3")));
        var history = projected[4];
        Assert.True(ContainsExactSequence(history,
            ("KeyboardType", "p", "8+2"), ("KeyboardPress", "p", "Enter"), ("RequireDisplayEquals", "p", "10"),
            ("ClickExactButton", "p", "Clear"), ("ClickExactButton", "p", "Back recall"), ("RequireDisplayEquals", "p", "10"),
            ("ClickExactButton", "p", "Clear"), ("KeyboardType", "p", "7*3"), ("KeyboardPress", "p", "Enter"),
            ("RequireDisplayEquals", "p", "21"), ("ClickExactButton", "p", "History"),
            ("RequireHistoryItemCountEquals", "p", "2"), ("ClickExactHistoryButton", "p", "8 + 2 = 10"),
            ("RequireDisplayEquals", "p", "10")));
        Assert.False(ContainsExactSequence(history, ("RequireHistoryItemCountEquals", "p", "3")));
        Assert.False(ContainsExactSequence(history, ("ClickExactButton", "p", "10")));
        Assert.False(ContainsExactSequence(history, ("ClickExactButton", "p", "Back recall"), ("RequireDisplayEquals", "p", "11")));
        Assert.False(ContainsExactSequence(history, ("RequireHistoryItemCountEquals", "p", "2"), ("ClickExactButton", "p", "History")));
        Assert.True(ContainsExactSequence(projected[6], ("RequireRestartFunction", "s", "function"),
            ("InvokeTrustedRestart", "s", "reopened"), ("ClickExactButton", "reopened", "History"),
            ("RequireHistoryItemCountEquals", "reopened", "1"), ("ClickExactHistoryButton", "reopened", "2 + 3 = 5"),
            ("RequireDisplayEquals", "reopened", "5")));
        Assert.All(projected, c => Assert.All(c.Steps, step => Assert.True(step.SourceLine > 0)));
        Assert.Throws<InvalidOperationException>(() => ProjectAssertions(history.Name,
            input.EvaluatorSource.Replace("count(p)!==2", "count(p)!==3", StringComparison.Ordinal)));
    }
}
