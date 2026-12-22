using System.Diagnostics;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class SecondLaunchTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_second_copy_explains_itself_and_leaves_the_first_copys_job_running()
    {
        await using var first = new TestHost();
        var project = await first.SeedProjectAsync();
        var jobs = first.Services.GetRequiredService<JobRunner>();
        var started = first.Blocking.Started.Task;
        var id = await jobs.EnqueueAsync(BlockingJobHandler.Kind, project.Id, new { }, null, Token);
        await started.WaitAsync(TestLimits.Stuck, Token);

        var (exit, errors) = await LaunchAsync(first.DataDirectory);

        Assert.Equal(1, exit);
        Assert.Contains("CodingAssistant is already running", errors);
        Assert.DoesNotContain("   at ", errors); // An explanation, not a stack trace.
        var store = first.Services.GetRequiredService<IJobStore>();
        Assert.Equal(JobState.Running, (await store.FindAsync(id, Token))!.State);
        first.Blocking.Release();
        Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(id, Token)).State);
    }

    // A real process: only that shows the exit code and message the launcher passes on to the owner.
    private static async Task<(int Exit, string Errors)> LaunchAsync(string dataDirectory)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CodingAssistant.Host.dll"));
        start.Environment["CodingAssistant__DataDirectory"] = dataDirectory;
        start.Environment["CodingAssistant__OwnerToken"] = TestHost.OwnerToken;
        using var process = Process.Start(start)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(Token);
            var errors = process.StandardError.ReadToEndAsync(Token);
            await process.WaitForExitAsync(Token).WaitAsync(TestLimits.Stuck, Token);
            _ = await output;
            return (process.ExitCode, await errors);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }
}
