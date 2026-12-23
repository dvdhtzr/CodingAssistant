using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Tests;

/// <summary>What must hold before the script that starts a container is even started. No container runs here.</summary>
public sealed class DockerWebTestRunnerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ca-web-tests-").FullName;

    private static string Tools
    {
        get
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(folder!.FullName, "CodingAssistant.slnx")))
            {
                folder = folder.Parent;
            }

            return Path.Combine(folder.FullName, "tools", "m4");
        }
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private DockerWebTestRunner Runner(string status = "PASSED", string? tools = null)
    {
        var node = Write("node.exe", "node");
        var docker = Write("docker.exe", "docker");
        var receipt = Write("receipt.json", JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            status,
            commit = new string('a', 40),
            recordedAtUtc = DateTimeOffset.UnixEpoch,
            nodeExe = node,
            nodeSha256 = Sha256Hex.Of("node").Value,
            dockerExe = docker,
            dockerSha256 = Sha256Hex.Of("docker").Value,
            engineVersion = "29.1.2",
            imageDigest = "playwright@sha256:1",
            toolsSha256 = tools ?? DockerWebTestRunner.ToolsHash(Tools),
        }));
        return new DockerWebTestRunner(new WebTestRunnerOptions(Tools, receipt));
    }

    [Fact]
    public void Only_the_hand_written_samples_may_run()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(Tools, "simple_web_allowed_versions.json")));
        var samples = file.RootElement.GetProperty("samples").EnumerateObject().ToArray();
        var runner = Runner();

        Assert.Equal(9, samples.Length);
        Assert.All(samples, s => Assert.Equal("sample:" + s.Name, runner.PermissionFor(s.Value.GetString()!)));
        Assert.Empty(file.RootElement.GetProperty("generated").EnumerateObject());
        Assert.Null(runner.PermissionFor(new string('0', 64)));
    }

    [Fact]
    public async Task A_version_that_is_not_on_the_list_is_refused_before_anything_starts()
    {
        var error = await Assert.ThrowsAsync<DomainException>(() => Runner().RunAsync(
            new WebTestRunRequest(new string('a', 32), "engineering-run:" + new string('b', 32), new string('0', 64), [], "{}", null!),
            _ => throw new InvalidOperationException("Nothing may start."), TestContext.Current.CancellationToken));

        Assert.Equal(ErrorCode.ExecutionUnavailable, error.Error);
    }

    [Fact]
    public void An_update_blocks_runs_until_the_safety_check_passes_again()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Docker Desktop on Windows is the only supported place.");

        Assert.True(Runner().Readiness().Ready);
        Assert.Equal("CHECKS_CHANGED", Runner(tools: new string('0', 64)).Readiness().Reason);
        Assert.Equal("SAFETY_CHECK_MISSING", Runner(status: "FAILED").Readiness().Reason);
        Assert.Equal("NOT_SUPPORTED_HERE", new DockerWebTestRunner(new WebTestRunnerOptions(null, "none")).Readiness().Reason);
        Assert.Equal("SAFETY_CHECK_MISSING", new DockerWebTestRunner(new WebTestRunnerOptions(Tools, Path.Combine(_folder, "none"))).Readiness().Reason);

        var runner = Runner();
        Assert.True(runner.Readiness().Ready);
        Write("docker.exe", "docker, updated");
        Assert.Equal((false, "DOCKER_CHANGED", null), (runner.Readiness().Ready, runner.Readiness().Reason, runner.Readiness().Pins));
        Write("node.exe", "node, updated");
        Assert.Equal("NODE_CHANGED", runner.Readiness().Reason);
    }

    [Fact]
    public async Task The_script_and_the_app_calculate_the_same_hash_of_the_checks()
    {
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("--input-type=module");
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add($"import {{toolsSha256}} from {JsonSerializer.Serialize(new Uri(Path.Combine(Tools, "simple_web_receipt.mjs")).AbsoluteUri)};console.log(toolsSha256());");
        using var node = Process.Start(start)!;
        var output = await node.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);

        Assert.Equal(output.Trim(), DockerWebTestRunner.ToolsHash(Tools));
    }
}
