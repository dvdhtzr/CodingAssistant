namespace CodingAssistant.Host.Tests;

/// <summary>
/// Runs the Windows acceptance script against stub build tools. It must fail when any step fails, and when real data changes.
/// </summary>
public sealed class WindowsAcceptanceScriptTests : IDisposable
{
    private const string Passed = "WINDOWS ACCEPTANCE: PASSED";
    private readonly OwnerScript _script = new("scripts/windows/Test-WindowsAcceptance.ps1", "dotnet", "npm", "npx", "node", "git");
    private readonly string _realData;

    public WindowsAcceptanceScriptTests()
    {
        _script.CopyFromRepository("Test-CodingAssistant.ps1");
        Directory.CreateDirectory(Path.Combine(_script.Root, "src", "CodingAssistant.Web"));
        File.WriteAllText(Path.Combine(_script.Root, "Directory.Build.props"), "<Project>\r\n</Project>\r\n");

        // One file with Windows-only code, one without. The report covers one line of two in the first.
        var windowsOnly = Path.Combine(_script.Root, "src", "WindowsOnly.cs");
        var portable = Path.Combine(_script.Root, "src", "Portable.cs");
        File.WriteAllText(windowsOnly, "if (!OperatingSystem.IsWindows()) return;");
        File.WriteAllText(portable, "return;");
        var fixtures = Directory.CreateDirectory(Path.Combine(_script.Root, "fixtures")).FullName;
        File.WriteAllText(Path.Combine(fixtures, "coverage.cobertura.xml"),
            $"""
            <coverage><packages><package><classes>
            <class filename="{portable}"><lines><line number="1" hits="5" /></lines></class>
            <class filename="{windowsOnly}"><lines><line number="1" hits="0" /><line number="2" hits="0" /></lines></class>
            <class filename="{windowsOnly}"><lines><line number="2" hits="3" /></lines></class>
            </classes></package></packages></coverage>
            """);
        File.WriteAllText(Path.Combine(fixtures, "tests.trx"),
            """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>
            <UnitTestResult testName="Good" outcome="Passed" /><UnitTestResult testName="Bad" outcome="Failed" />
            <UnitTestResult testName="Later" outcome="NotExecuted"><Output><ErrorInfo><Message>Needs Docker</Message></ErrorInfo></Output></UnitTestResult>
            </Results><TestDefinitions><UnitTest name="Good"><TestMethod codeBase="/any/folder/Sample.Tests.dll" name="Good" /></UnitTest></TestDefinitions></TestRun>
            """);
        AddTestProject("Sample.Tests");

        _realData = Directory.CreateDirectory(Path.Combine(_script.Root, "real")).FullName;
        File.WriteAllText(Path.Combine(_realData, "codingassistant-v2.db"), "real");
        _script.Environment["OS"] = "Windows_NT";
        _script.Environment["CodingAssistant__DataDirectory"] = _realData;
        _script.Environment["STUB_FIXTURES"] = fixtures;
        _script.Environment["STUB_REPORT"] = Path.Combine(_script.Root, "report");
    }

    public void Dispose() => _script.Dispose();

    [Fact]
    public async Task All_steps_passing_reports_passed_and_the_measured_coverage()
    {
        var (exit, output, _) = await RunAsync("none");

        Assert.Equal(0, exit);
        Assert.Contains(Passed, output);
        Assert.Contains("Files with Windows-only code: 1, lines covered: 1 of 2 (50%)", output);
        Assert.Contains(".NET tests: 3, failed: 1, skipped: 1", output);
        Assert.Contains("failed test: Bad", output);
        var report = Path.Combine(_script.Root, "report");
        Assert.Contains(Passed, await File.ReadAllTextAsync(Path.Combine(report, "summary.txt"), TestContext.Current.CancellationToken));
        Assert.Contains("Later: Needs Docker",
            await File.ReadAllTextAsync(Path.Combine(report, "skipped-tests.txt"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("npm ci", "Install the test browser")]
    [InlineData("npx playwright install", "Install the test browser")]
    [InlineData("dotnet build", "Full validation")]
    [InlineData("dotnet tool run dotnet-coverage", "Full validation")]
    [InlineData("npm run test:browser", "Full validation")]
    [InlineData("dotnet tool run dotnet-ef", "Database upgrades match the code")]
    public async Task A_failing_step_fails_the_run(string command, string step)
    {
        var (exit, output, _) = await RunAsync(command);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain(Passed, output);
        Assert.Contains("WINDOWS ACCEPTANCE: FAILED at " + step, output);
    }

    [Fact]
    public async Task Missing_coverage_fails_the_run()
    {
        _script.Environment.Remove("STUB_FIXTURES");

        var (exit, output, _) = await RunAsync("none");

        Assert.NotEqual(0, exit);
        Assert.Contains("WINDOWS ACCEPTANCE: FAILED at Read the test results, Measure the Windows-only code", output);
    }

    [Fact]
    public async Task A_test_project_without_results_fails_the_run_and_is_named()
    {
        AddTestProject("Crashed.Tests");

        var (exit, output, _) = await RunAsync("none");

        Assert.NotEqual(0, exit);
        Assert.Contains("No results from Crashed.Tests. See log.txt.", output);
        Assert.Contains("WINDOWS ACCEPTANCE: FAILED at Read the test results", output);
    }

    [Fact]
    public async Task A_change_to_the_real_data_fails_the_run()
    {
        _script.Environment["STUB_TOUCH"] = Path.Combine(_realData, "new-file");

        var (exit, output, _) = await RunAsync("none");

        Assert.NotEqual(0, exit);
        Assert.Contains("WINDOWS ACCEPTANCE: FAILED at Real data is unchanged", output);
    }

    private void AddTestProject(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_script.Root, "tests", name)).FullName;
        File.WriteAllText(Path.Combine(folder, name + ".csproj"), "<Project />");
    }

    private Task<(int Exit, string Output, string[] Calls)> RunAsync(string failing) =>
        _script.RunAsync("-ReportDirectory report", failing, TestContext.Current.CancellationToken);
}
