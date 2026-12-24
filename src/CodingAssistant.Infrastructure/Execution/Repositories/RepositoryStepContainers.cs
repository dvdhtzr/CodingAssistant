using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Infrastructure.Execution.Repositories;

/// <summary>The run could not be carried out as designed. The message is a fixed code.</summary>
internal sealed class RunBlockedException(string code) : Exception(code);

/// <summary>Creates the containers of one run: create, compare the settings, and only then start.</summary>
internal sealed class RepositoryStepContainers(IDockerCommand docker, string attempt, CancellationToken cancellation)
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(60);

    public static string FolderOf(RepositoryTarget target)
    {
        var slash = target.Path.LastIndexOf('/');
        return "/work/src" + (slash < 0 ? "" : "/" + target.Path[..slash]);
    }

    public async Task<DockerResult> StepAsync(string image, RepositoryNetwork network, string folder, string[] command, TimeSpan limit,
        Func<Stream, CancellationToken, Task>? input = null)
    {
        var id = await CreateAsync(RepositoryContainers.CreateStep(attempt, image, network, folder, command),
            RepositoryContainers.NetworkOf(attempt, network), true);
        return await FinishAsync(id, limit, input);
    }

    /// <summary>Starts a container that keeps running, and returns its ID.</summary>
    public async Task<string> KeepAsync(string image, string? owner, bool files, string folder, string[] settings, string[] command)
    {
        var id = await SharedAsync(image, owner, files, folder, settings, command);
        await RequireAsync(["start", id], "DOCKER_FAILED");
        return id;
    }

    public async Task<DockerResult> VisitAsync(string image, string owner, string[] command, TimeSpan limit) =>
        await FinishAsync(await SharedAsync(image, owner, false, "/tmp", [], command), limit);

    /// <summary>What a kept container printed so far.</summary>
    public async Task<string> LogsAsync(string id) => (await docker.RunAsync(["logs", "--tail", "200", id], Short, cancellation)).Output;

    public async Task<string> RequireAsync(IReadOnlyList<string> arguments, string code)
    {
        var result = await docker.RunAsync(arguments, Short, cancellation);
        return result.Code == 0 ? result.Output.Trim() : throw new RunBlockedException(code);
    }

    private Task<string> SharedAsync(string image, string? owner, bool files, string folder, string[] settings, string[] command) =>
        CreateAsync(RepositoryContainers.CreateShared(attempt, image, owner, files, folder, settings, command),
            owner is null ? "none" : "container:" + owner, files);

    private async Task<string> CreateAsync(string[] create, string network, bool files)
    {
        var id = await RequireAsync(create, "DOCKER_FAILED");
        var settings = await RequireAsync(["container", "inspect", id, "--format", "{{json .}}"], "DOCKER_FAILED");
        return RepositoryContainers.IsAsRequested(settings, attempt, network, files) ? id
            : throw new RunBlockedException("CONTAINER_SETTINGS_CHANGED");
    }

    private async Task<DockerResult> FinishAsync(string id, TimeSpan limit, Func<Stream, CancellationToken, Task>? input = null)
    {
        var result = await docker.RunAsync(["start", "-a", "-i", id], limit, cancellation, input);
        // Ends everything the step may have left running, before the next step uses the same files.
        await RequireAsync(["rm", "-f", id], "DOCKER_FAILED");
        return result;
    }
}
