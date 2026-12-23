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
        Assert.Equal(15, calls.Count(call => call.StartsWith("node tools/m4/", StringComparison.Ordinal)));
        // The program that tests projects is started by CodingAssistant only, never by this script.
        Assert.DoesNotContain(calls, call => call.Contains("simple_web_project", StringComparison.Ordinal));
        AssertOrder(calls, "simple_web_receipt.mjs --clear", "windows_docker_qualification.mjs", "simple_web_receipt.mjs --write");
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
        // The old result is gone and no new one is written, so CodingAssistant stays blocked.
        Assert.Contains(calls, call => call.Contains("simple_web_receipt.mjs --clear", StringComparison.Ordinal));
        Assert.DoesNotContain(calls, call => call.Contains("simple_web_receipt.mjs --write", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Nothing_runs_when_Docker_is_not_running()
    {
        var (exit, output, calls) = await RunAsync("docker info");

        Assert.NotEqual(0, exit);
        Assert.Contains("Docker is not running", output);
        Assert.DoesNotContain(calls, call => call.StartsWith("node", StringComparison.Ordinal));
    }

    private static void AssertOrder(string[] calls, params string[] parts)
    {
        var places = parts.Select(part => Array.FindIndex(calls, call => call.Contains(part, StringComparison.Ordinal))).ToArray();
        Assert.DoesNotContain(-1, places);
        Assert.Equal(places.Order(), places);
    }

    private Task<(int Exit, string Output, string[] Calls)> RunAsync(string failing) =>
        _script.RunAsync("-ReportDirectory report", failing, TestContext.Current.CancellationToken);
}
