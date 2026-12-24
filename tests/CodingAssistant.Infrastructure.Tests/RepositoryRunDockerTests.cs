using System.Diagnostics;
using System.IO.Compression;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Execution.Repositories;

namespace CodingAssistant.Infrastructure.Tests;

/// <summary>
/// Hand-written projects in real containers, with real package downloads. Only on the owner's computer, after
/// Test-DockerSafety.ps1 passed: set CA_REPOSITORY_RUNS_DOCKER to 1.
/// </summary>
public sealed class RepositoryRunDockerTests(ITestOutputHelper log)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DockerRepositoryRunner Runner() =>
        new(new DockerWebTestRunner(WebTestRunnerOptions.Default).VerifiedDocker, exe => new DockerCommand(exe));

    private async Task<RepositoryRunReport> RunAsync(byte[] archive, IReadOnlyList<RepositoryTarget> targets, CancellationToken cancellation,
        Action<RepositoryStepKind>? onStep = null)
    {
        var request = new RepositoryRunRequest(HexId.New(), new RepositoryArchiveReader().Fingerprint(archive), archive, targets);
        var report = await Runner().RunAsync(request, (step, _) =>
        {
            onStep?.Invoke(step);
            return Task.CompletedTask;
        }, cancellation);
        foreach (var step in report.Steps)
        {
            log.WriteLine($"== {step.Kind} {step.Part}: {step.Status} in {step.Seconds} s, {step.Tests} {step.Page?.Status} \"{step.Page?.Title}\" {step.Page?.Jpeg?.Length}\n{step.Output}");
            if (step.Page?.Jpeg is { } picture && Environment.GetEnvironmentVariable("CA_SHOTS") is { } folder)
            {
                await File.WriteAllBytesAsync(Path.Combine(folder, "run-" + step.Part + ".jpg"), picture, CancellationToken.None);
            }
        }

        log.WriteLine($"Reason: {report.Reason}; cleaned up: {report.CleanedUp}");
        return report;
    }

    private Task<RepositoryRunReport> SampleAsync(string name) =>
        RunAsync(RepositoryRunSamples.Archive(RepositoryRunSamples.Files(name)), RepositoryRunSamples.Targets(name), Token);

    private static List<GuideFile> TextFiles(byte[] archive)
    {
        using var zip = new ZipArchive(new MemoryStream(archive));
        var files = new List<GuideFile>();
        foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0 && e.Length < 192 * 1024))
        {
            using var reader = new StreamReader(entry.Open());
            files.Add(new GuideFile(entry.FullName[(entry.FullName.IndexOf('/') + 1)..], reader.ReadToEnd()));
        }

        return files;
    }

    private static void RequireOwner() => Assert.SkipUnless(Environment.GetEnvironmentVariable("CA_REPOSITORY_RUNS_DOCKER") == "1",
        "Explicit owner-local run with real Docker only.");

    private static async Task<string> LeftAsync()
    {
        var left = "";
        foreach (var list in new[] { "ps -aq", "network ls -q", "volume ls -q" })
        {
            using var docker = Process.Start(new ProcessStartInfo("docker", list + " --filter label=" + RepositoryContainers.Label) { RedirectStandardOutput = true })!;
            left += await docker.StandardOutput.ReadToEndAsync(CancellationToken.None);
        }

        return left.Trim();
    }

    [Fact]
    public async Task A_working_project_is_downloaded_built_and_tested()
    {
        RequireOwner();
        var report = await SampleAsync("working");

        Assert.Equal((null, true, ""), (report.Reason, report.CleanedUp, await LeftAsync()));
        Assert.All(report.Steps, s => Assert.Equal(RepositoryStepStatus.Passed, s.Status));
        Assert.Contains(report.Steps, s => s.Tests == new TestCounts(2, 0, 0));
        Assert.Contains(report.Steps, s => s.Output.Contains("built with react 19", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_broken_project_fails_for_the_right_reasons()
    {
        RequireOwner();
        var report = await SampleAsync("broken");

        Assert.Equal((null, true, ""), (report.Reason, report.CleanedUp, await LeftAsync()));
        var build = Assert.Single(report.Steps, s => s is { Part: "App", Kind: RepositoryStepKind.Build });
        Assert.Equal(RepositoryStepStatus.Failed, build.Status);
        Assert.Contains("CS0029", build.Output, StringComparison.Ordinal);
        var test = Assert.Single(report.Steps, s => s.Kind == RepositoryStepKind.Test);
        Assert.Equal((RepositoryStepStatus.Failed, new TestCounts(1, 1, 0)), (test.Status, test.Tests));
        Assert.Equal("SumTests.Adds", Assert.Single(test.FailedTests));
    }

    [Fact]
    public async Task A_project_that_tries_to_get_out_does_not_get_out()
    {
        RequireOwner();
        var report = await SampleAsync("escaping");

        Assert.Equal((null, true, ""), (report.Reason, report.CleanedUp, await LeftAsync()));
        Assert.Equal(new TestCounts(7, 0, 0), Assert.Single(report.Steps, s => s.Kind == RepositoryStepKind.Test).Tests);
    }

    [Fact]
    public async Task A_web_part_is_started_and_seen_without_any_way_out()
    {
        RequireOwner();
        var report = await SampleAsync("starting");

        Assert.Equal((null, true, ""), (report.Reason, report.CleanedUp, await LeftAsync()));
        var site = Assert.Single(report.Steps, s => s is { Kind: RepositoryStepKind.Start, Part: "Site" });
        Assert.Equal((RepositoryStepStatus.Passed, 200, "server closed, browser closed"), (site.Status, site.Page?.Status, site.Page?.Title));
        Assert.NotNull(site.Page?.Jpeg);
        var stops = Assert.Single(report.Steps, s => s is { Kind: RepositoryStepKind.Start, Part: "Stops" });
        Assert.Equal((RepositoryStepStatus.TimedOut, null), (stops.Status, stops.Page));
        Assert.Contains("The sample ends on purpose.", stops.Output, StringComparison.Ordinal);
    }

    /// <summary>A real project the owner allowed. CA_REPOSITORY_ARCHIVE names its archive, as GitHub gives it for the commit.</summary>
    [Fact]
    public async Task An_allowed_repository_is_downloaded_built_and_tested()
    {
        RequireOwner();
        var path = Environment.GetEnvironmentVariable("CA_REPOSITORY_ARCHIVE");
        Assert.SkipWhen(path is null, "Needs the archive of an allowed repository.");
        var archive = await File.ReadAllBytesAsync(path!, Token);

        var report = await RunAsync(archive, RepositoryTargets.Of(RunPlanner.Read(TextFiles(archive))), Token);

        Assert.StartsWith("repository:", Runner().PermissionFor(new RepositoryArchiveReader().Fingerprint(archive)), StringComparison.Ordinal);
        Assert.Equal((null, true, ""), (report.Reason, report.CleanedUp, await LeftAsync()));
    }

    [Fact]
    public async Task Stopping_a_run_leaves_nothing_behind()
    {
        RequireOwner();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var reached = false;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(
            RepositoryRunSamples.Archive(RepositoryRunSamples.Files("working")), RepositoryRunSamples.Targets("working"), stop.Token, step =>
            {
                if (step == RepositoryStepKind.Build && !reached)
                {
                    // Shortly after the build container started, while it is working.
                    reached = true;
                    stop.CancelAfter(TimeSpan.FromMilliseconds(700));
                }
            }));

        Assert.True(reached);
        Assert.Equal("", await LeftAsync());
    }
}
