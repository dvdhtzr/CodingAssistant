namespace CodingAssistant.Host.Tests;

/// <summary>Runs the Docker safety script against stub programs. It must never report a pass when a check failed.</summary>
public sealed class DockerSafetyScriptTests : IDisposable
{
    private const string Passed = "DOCKER SAFETY: PASSED";
    private readonly OwnerScript _script = new("scripts/windows/Test-DockerSafety.ps1", "docker", "node", "git");

    public DockerSafetyScriptTests() => _script.Environment["OS"] = "Windows_NT";

    public void Dispose() => _script.Dispose();

    [Fact]
    public async Task All_checks_passing_reports_passed()
    {
        var (exit, output, calls) = await RunAsync("none");

        Assert.Equal(0, exit);
        Assert.Contains(Passed, output);
        Assert.Equal(13, calls.Count(call => call.StartsWith("node tools/m4/", StringComparison.Ordinal)));
        // Generated projects have their own command. This script must never use it.
        Assert.DoesNotContain(calls, call => call.Contains("smoke_generated_zip", StringComparison.Ordinal));
        Assert.Contains(Passed, await File.ReadAllTextAsync(Path.Combine(_script.Root, "report", "summary.txt"),
            TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("node tools/m4/windows_docker_qualification.mjs", "Isolation of a simple container")]
    [InlineData("node tools/m4/windows_aet8_trusted_qualification.mjs", "Ten escape attempts, and good, broken and cheating samples")]
    [InlineData("node tools/m4/static_web_candidate_dispatch.mjs", "The route for project files, with samples")]
    [InlineData("node tools/m4/windows_simple_web_qualification.mjs", "Any simple web project, with good, broken and cheating samples")]
    [InlineData("docker ps", "No container is left behind")]
    public async Task A_failing_check_fails_the_run(string command, string check)
    {
        var (exit, output, calls) = await RunAsync(command);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain(Passed, output);
        Assert.Contains("DOCKER SAFETY: FAILED at " + check, output);
        Assert.Contains(calls, call => call.StartsWith("docker ps", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_runs_when_Docker_is_not_running()
    {
        var (exit, output, calls) = await RunAsync("docker info");

        Assert.NotEqual(0, exit);
        Assert.Contains("Docker is not running", output);
        Assert.DoesNotContain(calls, call => call.StartsWith("node", StringComparison.Ordinal));
    }

    private Task<(int Exit, string Output, string[] Calls)> RunAsync(string failing) =>
        _script.RunAsync("-ReportDirectory report", failing, TestContext.Current.CancellationToken);
}
