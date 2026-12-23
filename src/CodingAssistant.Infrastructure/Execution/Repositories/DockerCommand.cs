using System.Diagnostics;
using System.Text;

namespace CodingAssistant.Infrastructure.Execution.Repositories;

/// <summary><c>Code</c> is null when the command was stopped before it ended.</summary>
internal sealed record DockerResult(int? Code, string Output);

/// <summary>Starts the Docker command. Separate so that tests can take its place.</summary>
internal interface IDockerCommand
{
    /// <summary>Both outputs of the command are put together, and only the last part is kept.</summary>
    Task<DockerResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken cancellation, Func<Stream, CancellationToken, Task>? input = null);
}

internal sealed class DockerCommand(string dockerExe) : IDockerCommand
{
    internal const int MaxOutput = 400_000;

    // Only what Windows and the Docker command need. Nothing of the application's own settings is passed on.
    private static readonly string[] Inherited =
        ["SystemRoot", "SystemDrive", "windir", "PATH", "PATHEXT", "TEMP", "TMP", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "LOCALAPPDATA", "APPDATA", "ProgramData", "ProgramFiles"];

    public async Task<DockerResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken cancellation,
        Func<Stream, CancellationToken, Task>? input = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(dockerExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var kept = Inherited.Select(name => (name, value: Environment.GetEnvironmentVariable(name))).Where(v => v.value is not null).ToArray();
        start.Environment.Clear();
        foreach (var (name, value) in kept)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Docker did not start.");
        var output = new StringBuilder();
        var reading = Task.WhenAll(ReadAsync(process.StandardOutput, output), ReadAsync(process.StandardError, output));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        stop.CancelAfter(limit);
        try
        {
            await SendAsync(process, input, stop.Token);
            await process.WaitForExitAsync(stop.Token);
            await reading;
            return new DockerResult(process.ExitCode, Kept(output));
        }
        catch (OperationCanceledException)
        {
            // This ends the command on this computer. The caller removes the container.
            process.Kill(entireProcessTree: true);
            await reading;
            cancellation.ThrowIfCancellationRequested();
            return new DockerResult(null, Kept(output));
        }
    }

    private static async Task SendAsync(Process process, Func<Stream, CancellationToken, Task>? input, CancellationToken cancellation)
    {
        try
        {
            if (input is not null)
            {
                await input(process.StandardInput.BaseStream, cancellation);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The command ended early. Its exit code says why.
        }
    }

    private static async Task ReadAsync(StreamReader reader, StringBuilder output)
    {
        var buffer = new char[4096];
        for (int read; (read = await reader.ReadAsync(buffer)) > 0;)
        {
            lock (output)
            {
                output.Append(buffer, 0, read);
                if (output.Length > MaxOutput * 2)
                {
                    output.Remove(0, output.Length - MaxOutput);
                }
            }
        }
    }

    private static string Kept(StringBuilder output)
    {
        lock (output)
        {
            return output.Length > MaxOutput ? output.ToString(output.Length - MaxOutput, MaxOutput) : output.ToString();
        }
    }
}
