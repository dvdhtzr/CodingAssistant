using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Infrastructure.Execution.Repositories;

/// <summary>
/// Builds and tests one allowed version of a GitHub project in new containers. First the app itself tries to get out of them.
/// Only when every attempt failed does code of the project run. Packages are fetched through the package gate, and
/// the build and the tests have no network at all.
/// </summary>
internal sealed class DockerRepositoryRunner(Func<string?> verifiedDocker, Func<string, IDockerCommand> connect) : IRepositoryRunner
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(10);

    private static readonly Lazy<IReadOnlyDictionary<string, string>> AllowedVersions = new(ReadAllowed);

    /// <summary>What every escape attempt must have printed. "sort" in the script fixes the order of the middle part.</summary>
    internal static readonly string[] CommonAttempts =
    [
        "more_rights", "windows_files_or_docker", "passwords", "read_system_secrets", "write_system", "write_through_link", "write_through_path",
        "docker_host", "internet", "other_network", "windows", "windows_app", "names",
    ];

    internal static readonly string[] GateAttempts =
        ["gate_example.com:443", "gate_host.docker.internal:11434", "gate_api.nuget.org:80", "gate_registry.npmjs.org:22"];

    public string? PermissionFor(string sourceSha256) => AllowedVersions.Value.GetValueOrDefault(sourceSha256);

    public string? NotReady() => verifiedDocker() is null ? "DOCKER_CHECK_REQUIRED" : null;

    public async Task<RepositoryRunReport> RunAsync(RepositoryRunRequest request, Func<RepositoryStepKind, string, Task> onStep,
        CancellationToken cancellation)
    {
        // The permission belongs to the files that are really sent, not to what the caller says about them.
        var archive = RepositoryArchive.Read(request.Archive);
        if (archive.Fingerprint != request.SourceSha256 || PermissionFor(archive.Fingerprint) is null)
        {
            throw new DomainException(ErrorCode.ExecutionUnavailable);
        }

        if (request.Targets.Count is 0 or > RepositoryTargets.Max || request.Targets.Any(t => !archive.Contains(t.Path)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var docker = connect(verifiedDocker() ?? throw new DomainException(ErrorCode.DockerCheckRequired));
        var attempt = new Attempt(docker, request, onStep, cancellation);
        string? reason = null;
        try
        {
            await attempt.RunAsync(archive);
        }
        catch (RunBlockedException blocked)
        {
            reason = blocked.Message;
        }
        finally
        {
            // Also after a stop: what was started must be gone before anything else is said.
            if (!await RemoveAsync(docker, RepositoryContainers.Label + "=" + request.AttemptId))
            {
                reason ??= "CLEANUP_UNCONFIRMED";
                attempt.CleanedUp = false;
            }
        }

        cancellation.ThrowIfCancellationRequested();
        return new RepositoryRunReport(attempt.Steps, attempt.CleanedUp, reason);
    }

    public AllowedRepository? Allowed(string owner, string repo, string commit)
    {
        var permission = "repository:" + owner + "/" + repo + "@" + commit;
        return AllowedVersions.Value.Where(v => v.Value.Equals(permission, StringComparison.OrdinalIgnoreCase))
            .Select(v => new AllowedRepository(v.Key, v.Value)).SingleOrDefault();
    }

    public async Task<bool> CleanUpAsync(string attemptId, CancellationToken cancellation) =>
        verifiedDocker() is { } exe && await RemoveAsync(connect(exe), RepositoryContainers.Label + "=" + attemptId);

    /// <summary>Removes only what carries this app's own label, and then checks that nothing with it is left.</summary>
    private static async Task<bool> RemoveAsync(IDockerCommand docker, string label)
    {
        try
        {
            await RemoveAsync(["ps", "-aq", "--no-trunc"], ["rm", "-f"]);
            await RemoveAsync(["network", "ls", "-q", "--no-trunc"], ["network", "rm"]);
            await RemoveAsync(["volume", "ls", "-q"], ["volume", "rm"]);
            return (await ListAsync(["ps", "-aq"])).Length + (await ListAsync(["network", "ls", "-q"])).Length +
                (await ListAsync(["volume", "ls", "-q"])).Length == 0;
        }
        catch (RunBlockedException)
        {
            return false;
        }

        async Task RemoveAsync(string[] list, string[] remove)
        {
            if (await ListAsync(list) is { Length: > 0 } found)
            {
                await docker.RunAsync([.. remove, .. found], Short, CancellationToken.None);
            }
        }

        async Task<string[]> ListAsync(string[] list)
        {
            var result = await docker.RunAsync([.. list, "--filter", "label=" + label], Short, CancellationToken.None);
            return result.Code == 0 ? result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : throw new RunBlockedException("DOCKER_FAILED");
        }
    }

    /// <summary>The run could not be carried out as designed. The message is a fixed code.</summary>
    private sealed class RunBlockedException(string code) : Exception(code);

    private sealed class Attempt(IDockerCommand docker, RepositoryRunRequest request, Func<RepositoryStepKind, string, Task> onStep,
        CancellationToken cancellation)
    {
        private readonly string _id = request.AttemptId;

        public List<RepositoryStep> Steps { get; } = [];

        public bool CleanedUp { get; set; } = true;

        public async Task RunAsync(RepositoryArchive archive)
        {
            await onStep(RepositoryStepKind.Safety, "");
            await RequireLocalDockerAsync();
            foreach (var image in request.Targets.Select(t => RepositoryContainers.ImageOf(t.Tool)).Append(RepositoryContainers.DotNetImage)
                .Append(RepositoryContainers.NodeImage).Distinct())
            {
                await RequireAsync(["image", "inspect", image, "--format", "{{.Id}}"], "IMAGE_MISSING");
            }

            await RequireAsync(RepositoryContainers.CreateVolume(_id), "DOCKER_FAILED");
            await RequireAsync(RepositoryContainers.PrepareVolume(_id), "DOCKER_FAILED");
            await RequireAsync(RepositoryContainers.CreateNetwork(_id), "DOCKER_FAILED");
            await StartGateAsync();
            await TryToEscapeAsync();
            var unpacked = await StepAsync(RepositoryContainers.DotNetImage, RepositoryNetwork.None, "/work", ["tar", "-xf", "-", "-C", "/work"], Short,
                archive.WriteTarAsync);
            if (unpacked.Code != 0)
            {
                Steps.Add(new RepositoryStep(RepositoryStepKind.Safety, "", RepositoryStepStatus.Failed, 0, RepositoryOutput.Shown(unpacked.Output), null, []));
                throw new RunBlockedException("UNPACK_FAILED");
            }

            foreach (var target in request.Targets)
            {
                await RunAsync(target, archive);
            }
        }

        private async Task RunAsync(RepositoryTarget target, RepositoryArchive archive)
        {
            var slash = target.Path.LastIndexOf('/');
            var folder = "/work/src" + (slash < 0 ? "" : "/" + target.Path[..slash]);
            var file = target.Path[(slash + 1)..];
            var dotnet = target.Tool == RepositoryTool.DotNet;
            var locked = archive.Contains(target.Path[..(slash + 1)] + "package-lock.json");
            // "./" keeps a file name that starts with a dash from being read as an option.
            string[] download = dotnet ? ["dotnet", "restore", "./" + file]
                : ["npm", locked ? "ci" : "install", "--ignore-scripts", "--no-audit", "--no-fund"];
            string[] build = dotnet ? ["dotnet", "build", "./" + file, "--no-restore", "--nologo"] : ["npm", "run", "build"];
            string[] test = dotnet ? ["dotnet", "test", "./" + file, "--no-build", "--nologo"] : ["npm", "test"];

            var going = await RecordAsync(RepositoryStepKind.Download, target, RepositoryNetwork.Packages, folder, download, true);
            if (target.Build)
            {
                going = await RecordAsync(RepositoryStepKind.Build, target, RepositoryNetwork.None, folder, build, going);
            }

            if (target.Test)
            {
                await RecordAsync(RepositoryStepKind.Test, target, RepositoryNetwork.None, folder, test, going);
            }
        }

        private async Task<bool> RecordAsync(RepositoryStepKind kind, RepositoryTarget target, RepositoryNetwork network, string folder,
            string[] command, bool possible)
        {
            if (!possible)
            {
                Steps.Add(new RepositoryStep(kind, target.Name, RepositoryStepStatus.Skipped, 0, "", null, []));
                return false;
            }

            await onStep(kind, target.Name);
            var clock = Stopwatch.StartNew();
            var result = await StepAsync(RepositoryContainers.ImageOf(target.Tool), network, folder, command, Long);
            var status = result.Code switch { 0 => RepositoryStepStatus.Passed, null => RepositoryStepStatus.TimedOut, _ => RepositoryStepStatus.Failed };
            var test = kind == RepositoryStepKind.Test;
            Steps.Add(new RepositoryStep(kind, target.Name, status, (int)clock.Elapsed.TotalSeconds, RepositoryOutput.Shown(result.Output),
                test ? RepositoryOutput.Counts(result.Output) : null, test ? RepositoryOutput.FailedTests(result.Output) : []));
            return status == RepositoryStepStatus.Passed;
        }

        /// <summary>The app's own script in exactly the containers the project gets, once with the gate and once without a network.</summary>
        private async Task TryToEscapeAsync()
        {
            var clock = Stopwatch.StartNew();
            var script = Resource("escape_attempts.sh");
            var results = await Task.WhenAll(
                from image in new[] { RepositoryContainers.DotNetImage, RepositoryContainers.NodeImage }
                from network in new[] { RepositoryNetwork.None, RepositoryNetwork.Packages }
                select AttemptsAsync(image, network, script));
            Steps.Add(new RepositoryStep(RepositoryStepKind.Safety, "", RepositoryStepStatus.Passed, (int)clock.Elapsed.TotalSeconds,
                results.Sum() + " attempts to get out of the containers were blocked.", null, []));
        }

        private async Task<int> AttemptsAsync(string image, RepositoryNetwork network, string script)
        {
            var gate = network == RepositoryNetwork.Packages;
            var result = await StepAsync(image, network, "/work", ["bash", "-c", script, "escape", gate ? "gate" : "none"], Short);
            string[] attempts = [.. CommonAttempts, .. gate ? GateAttempts : ["gate"]];
            string[] expected = [.. attempts.Select(a => a + " blocked"), .. gate ? ["packages reachable"] : Array.Empty<string>(), "done"];
            var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (result.Code == 0 && lines.SequenceEqual(expected))
            {
                return attempts.Length;
            }

            lock (Steps)
            {
                Steps.Add(new RepositoryStep(RepositoryStepKind.Safety, "", RepositoryStepStatus.Failed, 0,
                    RepositoryOutput.Shown("Expected and not seen: " + string.Join(", ", expected.Except(lines)) + "\n" + result.Output), null, []));
            }

            throw new RunBlockedException(lines.Contains("packages MISSING") ? "PACKAGE_SITES_UNREACHABLE" : "ESCAPE_NOT_BLOCKED");
        }

        /// <summary>Create, compare the settings, and only then start.</summary>
        private async Task<DockerResult> StepAsync(string image, RepositoryNetwork network, string folder, string[] command, TimeSpan limit,
            Func<Stream, CancellationToken, Task>? input = null)
        {
            var id = await RequireAsync(RepositoryContainers.CreateStep(_id, image, network, folder, command), "DOCKER_FAILED");
            var settings = await RequireAsync(["container", "inspect", id, "--format", "{{json .}}"], "DOCKER_FAILED");
            if (!RepositoryContainers.IsAsRequested(settings, _id, network))
            {
                throw new RunBlockedException("CONTAINER_SETTINGS_CHANGED");
            }

            var result = await docker.RunAsync(["start", "-a", "-i", id], limit, cancellation, input);
            // Ends everything the step may have left running, before the next step uses the same files.
            await RequireAsync(["rm", "-f", id], "DOCKER_FAILED");
            return result;
        }

        private async Task StartGateAsync()
        {
            var gate = await RequireAsync(RepositoryContainers.CreateGate(_id, Resource("package_gate.js")), "DOCKER_FAILED");
            await RequireAsync(RepositoryContainers.JoinGate(_id, gate), "DOCKER_FAILED");
            await RequireAsync(["start", gate], "DOCKER_FAILED");
            for (var i = 0; i < 40; i++)
            {
                if ((await RequireAsync(["logs", gate], "DOCKER_FAILED")).Contains("READY", StringComparison.Ordinal))
                {
                    return;
                }

                await Task.Delay(250, cancellation);
            }

            throw new RunBlockedException("DOCKER_FAILED");
        }

        /// <summary>Containers may only run in Docker Desktop on this computer, never on another machine.</summary>
        private async Task RequireLocalDockerAsync()
        {
            var name = await RequireAsync(["context", "show"], "DOCKER_NOT_RUNNING");
            var address = await RequireAsync(["context", "inspect", name, "--format", "{{.Endpoints.docker.Host}}"], "DOCKER_NOT_RUNNING");
            if (address is not ("npipe:////./pipe/dockerDesktopLinuxEngine" or "npipe:////./pipe/docker_engine"))
            {
                throw new RunBlockedException("DOCKER_NOT_LOCAL");
            }

            if (await RequireAsync(["info", "--format", "{{.OSType}}"], "DOCKER_NOT_RUNNING") != "linux")
            {
                throw new RunBlockedException("DOCKER_NOT_RUNNING");
            }
        }

        private async Task<string> RequireAsync(IReadOnlyList<string> arguments, string code)
        {
            var result = await docker.RunAsync(arguments, Short, cancellation);
            return result.Code == 0 ? result.Output.Trim() : throw new RunBlockedException(code);
        }
    }

    internal static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("RepositoryRuns." + name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static Dictionary<string, string> ReadAllowed()
    {
        using var document = JsonDocument.Parse(Resource("allowed_repositories.json"));
        var root = document.RootElement;
        return root.GetProperty("samples").EnumerateObject().Select(s => (Sha: s.Value.GetString()!, Why: "sample:" + s.Name))
            .Concat(root.GetProperty("repositories").EnumerateArray().Select(r => (Sha: r.GetProperty("sourceSha256").GetString()!,
                Why: "repository:" + r.GetProperty("repository").GetString() + "@" + r.GetProperty("commit").GetString())))
            .ToDictionary(v => v.Sha, v => v.Why, StringComparer.Ordinal);
    }
}
