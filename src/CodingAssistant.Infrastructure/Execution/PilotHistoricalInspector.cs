using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using CodingAssistant.Domain;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>
/// Invokes only the pinned, read-only legacy historical inspector. No generated source,
/// native execution, container creation, admission or cleanup authority is granted.
/// Not registered with the host until the remaining control-plane dependencies are ported.
/// </summary>
internal static class PilotHistoricalInspector
{
    internal static ProcessStartInfo CreateStartInfo(PilotInspectorBinding binding)
    {
        var start = new ProcessStartInfo(binding.NodeExecutable)
        {
            WorkingDirectory = Path.GetDirectoryName(binding.Script)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false, true),
            StandardOutputEncoding = new UTF8Encoding(false, true),
            StandardErrorEncoding = new UTF8Encoding(false, true),
        };
        foreach (var name in start.Environment.Keys.ToArray())
        {
            if (name.StartsWith("NODE_", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("OPENSSL_CONF", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("OPENSSL_MODULES", StringComparison.OrdinalIgnoreCase))
            {
                start.Environment.Remove(name);
            }
        }

        start.Environment["CA_PILOT_NODE_SHA256"] = binding.NodeSha256;
        start.Environment["CA_EVALUATION_DOCKER_EXE"] = binding.DockerExecutable;
        start.Environment["CA_EVALUATION_DOCKER_SHA256"] = binding.DockerSha256;
        start.ArgumentList.Add(binding.Script);
        start.ArgumentList.Add("--stdin");
        return start;
    }

    internal static async Task<PilotHistoricalInspection> InspectAsync(PilotInspectorBinding binding,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        binding.VerifyFiles();
        var start = CreateStartInfo(binding);
        if (HasOverride(start, "DOCKER_HOST") || HasOverride(start, "DOCKER_CONTEXT"))
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        // No caller-controlled executable, command-line options or arbitrary request JSON.
        using var process = new Process { StartInfo = start };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadline.Token);
        var token = linked.Token;
        void StopProcess()
        {
            // Best effort for this read-only subprocess; process exit is not a cleanup receipt.
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or NotSupportedException)
            {
                // Failure to kill cannot be interpreted as cleanup success.
            }
        }

        async Task<string> ReadAsync(TextReader reader, int limit)
        {
            try
            {
                return await EvaluationBinderPins.ReadBoundedAsync(reader, limit, token);
            }
            catch
            {
                // Overflow or decoding failure cancels the other pipe, writer and exit wait.
                await linked.CancelAsync();
                throw;
            }
        }

        async Task WriteAsync()
        {
            try
            {
                await process.StandardInput.WriteAsync(binding.Payload.AsMemory(), token);
                await process.StandardInput.FlushAsync(token);
                process.StandardInput.Close();
            }
            catch
            {
                await linked.CancelAsync();
                throw;
            }
        }

        try
        {
            token.ThrowIfCancellationRequested();
            if (!process.Start())
            {
                throw new DomainException(ErrorCode.EvaluationBinderUnavailable);
            }

            using var registration = token.Register(StopProcess);
            var stdout = ReadAsync(process.StandardOutput, 90000);
            var stderr = ReadAsync(process.StandardError, 8192);
            var write = WriteAsync();
            var exit = process.WaitForExitAsync(token);
            await Task.WhenAll(stdout, stderr, write, exit);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                // Do not propagate arbitrary process diagnostics or provider-supplied error strings.
                throw new DomainException(ErrorCode.PilotHostResponseInvalid);
            }

            var result = binding.Complete(await stdout);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            cancellation.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception) when (deadline.IsCancellationRequested)
        {
            throw new DomainException(ErrorCode.EvaluationBinderTimeout);
        }
        catch (Exception exception) when (exception is IOException or Win32Exception or InvalidOperationException or
            DecoderFallbackException)
        {
            await linked.CancelAsync();
            throw new DomainException(ErrorCode.EvaluationBinderUnavailable);
        }
        finally
        {
            StopProcess();
        }
    }

    private static bool HasOverride(ProcessStartInfo start, string name) =>
        start.Environment.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value);
}
