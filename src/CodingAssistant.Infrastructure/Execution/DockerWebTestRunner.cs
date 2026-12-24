using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Where the checked-in Docker tools and the result of the last safety check are.</summary>
public sealed record WebTestRunnerOptions(string? ToolsDirectory, string ReceiptPath)
{
    public static WebTestRunnerOptions Default { get; } = new(FindTools(), Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodingAssistant", "docker-safety.json"));

    // The application runs from a build folder inside its own repository.
    private static string? FindTools()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "CodingAssistant.slnx")))
            {
                var tools = Path.Combine(folder.FullName, "tools", "m4");
                return File.Exists(Path.Combine(tools, DockerWebTestRunner.Script)) ? tools : null;
            }
        }

        return null;
    }
}

/// <summary>
/// Starts <c>tools/m4/simple_web_project.mjs</c>, which runs one approved version in a new container and removes the container
/// again. Project files are sent to it as text and never written to or run on this computer. The versions that may run are
/// built into this assembly, and the script checks its own copy of that list too.
/// </summary>
internal sealed class DockerWebTestRunner(WebTestRunnerOptions options) : IWebTestRunner
{
    internal const string Script = "simple_web_project.mjs";

    private const int MaxLine = 400_000;
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CleanupTime = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Only what Windows, Node.js and the Docker command need. Nothing of the application's own settings is passed on.
    private static readonly string[] Inherited =
        ["SystemRoot", "SystemDrive", "windir", "PATH", "PATHEXT", "TEMP", "TMP", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "LOCALAPPDATA", "APPDATA", "ProgramData", "ProgramFiles"];

    private static readonly IReadOnlyDictionary<string, string> Allowed = ReadAllowed();

    private readonly ConcurrentDictionary<string, (long Length, DateTime Written, string Sha256)> _hashes = new(StringComparer.OrdinalIgnoreCase);

    internal sealed record Receipt(int SchemaVersion, string Status, string Commit, DateTimeOffset RecordedAtUtc, string NodeExe, string NodeSha256,
        string DockerExe, string DockerSha256, string EngineVersion, string ImageDigest, string ToolsSha256);

    private sealed record Report(IReadOnlyList<WebTestProblem> Problems, IReadOnlyList<WebTestResult> Results);

    private sealed record Result(string Status, string AttemptId, string? ContainerId, bool ContainerRemoved, bool CleanupDebt, string? Reason, Report? Report);

    private sealed record Message(string? Stage, Result? Result);

    public string? PermissionFor(string sourceSha256) => Allowed.GetValueOrDefault(sourceSha256);

    public WebTestReadiness Readiness() => Check().Readiness;

    /// <summary>The Docker command that the last safety check passed with, or null when it changed or was never checked.</summary>
    internal string? VerifiedDocker() => Check().Receipt?.DockerExe;

    public async Task<WebTestReport> RunAsync(WebTestRunRequest request, Func<string, Task> onStage, CancellationToken cancellation)
    {
        if (PermissionFor(request.SourceSha256) is null)
        {
            throw new DomainException(ErrorCode.ExecutionUnavailable);
        }

        var (readiness, receipt) = Check();
        if (receipt is null || readiness.Pins != request.Pins)
        {
            throw new DomainException(ErrorCode.DockerCheckRequired);
        }

        cancellation.ThrowIfCancellationRequested();
        using var process = Start(receipt);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None); // Read so that it cannot block; never kept.
        var reading = ReadAsync(process, request.AttemptId, onStage);
        try
        {
            await SendAsync(process, JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                request.AttemptId,
                request.Origin,
                request.SourceSha256,
                files = request.Files.Select(f => new { f.Path, f.Content }),
                testList = JsonSerializer.Deserialize<JsonElement>(request.TestsJson),
                receipt = new { receipt.EngineVersion, receipt.ToolsSha256, receipt.ImageDigest },
            }, Json));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(Longest);
            try
            {
                await reading.WaitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                // The script stops the container, removes it and still reports what it did.
                await SendAsync(process, "cancel");
                await reading.WaitAsync(CleanupTime, CancellationToken.None);
            }

            process.StandardInput.Close();
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(CleanupTime, CancellationToken.None);
            await errors;
            return await reading ?? Lost("SIMPLE_WEB_RUNNER_FAILED");
        }
        catch (TimeoutException)
        {
            return Lost("SIMPLE_WEB_RUNNER_STUCK");
        }
        finally
        {
            await EndAsync(process);
        }
    }

    // The end of its input makes the script remove its container, so it gets that chance before it is stopped by force.
    private static async Task EndAsync(Process process)
    {
        if (process.HasExited)
        {
            return;
        }

        try
        {
            process.StandardInput.Close();
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(CleanupTime, CancellationToken.None);
        }
        catch (Exception exception) when (exception is TimeoutException or IOException)
        {
            process.Kill(entireProcessTree: true);
        }
    }

    // Without a report nobody confirmed that the container is gone.
    private static WebTestReport Lost(string reason) => new("VERIFICATION_BLOCKED", [], [], null, false, true, reason);

    private Process Start(Receipt receipt)
    {
        var start = new ProcessStartInfo(receipt.NodeExe)
        {
            WorkingDirectory = options.ToolsDirectory!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(Path.Combine(options.ToolsDirectory!, Script));
        var kept = Inherited.Select(name => (name, value: Environment.GetEnvironmentVariable(name))).Where(v => v.value is not null).ToArray();
        start.Environment.Clear();
        foreach (var (name, value) in kept)
        {
            start.Environment[name] = value;
        }

        start.Environment["CA_PILOT_NODE_SHA256"] = receipt.NodeSha256;
        start.Environment["CA_PILOT_DOCKER_EXE"] = receipt.DockerExe;
        start.Environment["CA_PILOT_DOCKER_SHA256"] = receipt.DockerSha256;
        return Process.Start(start) ?? throw new DomainException(ErrorCode.ExecutionUnavailable);
    }

    private static async Task SendAsync(Process process, string line)
    {
        try
        {
            await process.StandardInput.WriteAsync(line + "\n");
            await process.StandardInput.FlushAsync();
        }
        catch (IOException)
        {
            // The script already ended. What it reported, if anything, decides the result.
        }
    }

    private static async Task<WebTestReport?> ReadAsync(Process process, string attemptId, Func<string, Task> onStage)
    {
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            Message? message;
            try
            {
                message = line.Length <= MaxLine ? JsonSerializer.Deserialize<Message>(line, Json) : null;
            }
            catch (JsonException)
            {
                message = null;
            }

            switch (message)
            {
                case { Result: { } result } when result.AttemptId == attemptId && WebTestRun.Statuses.Contains(result.Status, StringComparer.Ordinal):
                    return new WebTestReport(result.Status, result.Report?.Problems ?? [], result.Report?.Results ?? [], result.ContainerId,
                        result.ContainerRemoved, result.CleanupDebt, result.Reason);
                case { Stage: { } stage }:
                    await onStage(stage);
                    break;
                default:
                    return null;
            }
        }

        return null;
    }

    private (WebTestReadiness Readiness, Receipt? Receipt) Check()
    {
        if (!OperatingSystem.IsWindows() || options.ToolsDirectory is null)
        {
            return Refused("NOT_SUPPORTED_HERE");
        }

        Receipt? receipt;
        try
        {
            receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(options.ReceiptPath), Json);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return Refused("SAFETY_CHECK_MISSING");
        }

        if (receipt is not { SchemaVersion: 1, Status: "PASSED", EngineVersion.Length: > 0, ImageDigest.Length: > 0 } ||
            !Path.IsPathFullyQualified(receipt.NodeExe ?? "") || !Path.IsPathFullyQualified(receipt.DockerExe ?? ""))
        {
            return Refused("SAFETY_CHECK_MISSING");
        }

        if (HashOf(receipt.NodeExe!) != receipt.NodeSha256)
        {
            return Refused("NODE_CHANGED", receipt.RecordedAtUtc);
        }

        if (HashOf(receipt.DockerExe!) != receipt.DockerSha256)
        {
            return Refused("DOCKER_CHANGED", receipt.RecordedAtUtc);
        }

        return ToolsHash(options.ToolsDirectory) != receipt.ToolsSha256
            ? Refused("CHECKS_CHANGED", receipt.RecordedAtUtc)
            : (new WebTestReadiness(true, null, receipt.RecordedAtUtc, new WebTestPins(receipt.NodeSha256, receipt.DockerSha256,
                receipt.ToolsSha256, receipt.EngineVersion, receipt.ImageDigest)), receipt);
    }

    private static (WebTestReadiness, Receipt?) Refused(string reason, DateTimeOffset? recorded = null) =>
        (new WebTestReadiness(false, reason, recorded, null), null);

    private string? HashOf(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.LinkTarget is not null)
            {
                return null;
            }

            if (_hashes.TryGetValue(path, out var known) && known.Length == file.Length && known.Written == file.LastWriteTimeUtc)
            {
                return known.Sha256;
            }

            using var stream = file.OpenRead();
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
            _hashes[path] = (file.Length, file.LastWriteTimeUtc, hash);
            return hash;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The same hash as <c>toolsSha256</c> in <c>simple_web_receipt.mjs</c>: every script, with Windows line endings ignored.</summary>
    internal static string ToolsHash(string folder) => Sha256Hex.Of(string.Join('\n', Directory.EnumerateFiles(folder, "*.mjs")
        .Select(path => (Name: Path.GetFileName(path), Path: path)).OrderBy(f => f.Name, StringComparer.Ordinal)
        .Select(f => f.Name + "\t" + Sha256Hex.Of(File.ReadAllText(f.Path).Replace("\r\n", "\n", StringComparison.Ordinal)).Value))).Value;

    private static Dictionary<string, string> ReadAllowed()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("WebTests.AllowedVersions")!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("samples").EnumerateObject().Select(v => (v.Value.GetString()!, "sample:" + v.Name))
            .Concat(document.RootElement.GetProperty("generated").EnumerateObject().Select(v => (v.Value.GetString()!, "generated:" + v.Name)))
            .ToDictionary(v => v.Item1, v => v.Item2, StringComparer.Ordinal);
    }
}
