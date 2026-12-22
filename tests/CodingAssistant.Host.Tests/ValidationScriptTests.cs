namespace CodingAssistant.Host.Tests;

/// <summary>Runs the owner's validation script against stub build tools, so a failing step can never print PASSED.</summary>
public sealed class ValidationScriptTests : IDisposable
{
    private const string Passed = "CODINGASSISTANT CONSOLIDATED VALIDATION: PASSED";
    private readonly OwnerScript _script = new("Test-CodingAssistant.ps1", "dotnet", "npm", "git");

    public ValidationScriptTests() =>
        Directory.CreateDirectory(Path.Combine(_script.Root, "src", "CodingAssistant.Web"));

    public void Dispose() => _script.Dispose();

    [Theory]
    [InlineData("dotnet build", "")]
    [InlineData("dotnet format", "")]
    [InlineData("dotnet test", "")]
    [InlineData("npm run lint", "")]
    [InlineData("npm run format:check", "")]
    [InlineData("npm test", "")]
    [InlineData("npm run build", "")]
    [InlineData("npm ci", "-Full")]
    [InlineData("npm run test:browser", "-Full")]
    [InlineData("dotnet tool restore", "-ReportDirectory .")]
    public async Task A_failing_step_stops_the_script_and_never_reports_passed(string step, string arguments)
    {
        var (exit, output, calls) = await _script.RunAsync(arguments, step, TestContext.Current.CancellationToken);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain(Passed, output);
        Assert.Contains("FAILED at '" + step + "'", output);
        Assert.StartsWith(step, calls[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_test_run_with_a_report_stops_the_script()
    {
        var (exit, output, calls) = await _script.RunAsync("-ReportDirectory .", "dotnet tool run dotnet-coverage",
            TestContext.Current.CancellationToken);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain(Passed, output);
        Assert.Contains("FAILED at 'dotnet test'", output);
        Assert.Contains("-- dotnet test --solution CodingAssistant.slnx", calls[^1]);
    }

    [Fact]
    public async Task All_steps_passing_reports_passed()
    {
        var (exit, output, calls) = await _script.RunAsync("-Full", "none", TestContext.Current.CancellationToken);

        Assert.Equal(0, exit);
        Assert.Contains(Passed, output);
        Assert.Equal(9, calls.Count(call => !call.StartsWith("git", StringComparison.Ordinal)));
    }
}
