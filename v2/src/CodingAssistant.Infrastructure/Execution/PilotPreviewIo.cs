using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Byte-exact bounded I/O and fail-fast sibling coordination for the fixed preview only.</summary>
internal static class PilotPreviewIo
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static byte[] Encode(string request)
    {
        var bytes = Utf8.GetBytes(request);
        if (bytes.Length is < 1 or > PilotTransportRequest.RequestByteLimit)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        return bytes;
    }

    internal static byte[] Drain(Stream stream, int limit)
    {
        using var result = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            var count = stream.Read(buffer, 0, buffer.Length);
            if (count == 0)
            {
                return result.ToArray();
            }

            if (count > limit - result.Length)
            {
                throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
            }

            result.Write(buffer, 0, count);
        }
    }

    internal static string Decode(int exitCode, byte[] stdout, byte[] stderr)
    {
        if (exitCode != 0 || stderr.Length != 0 || stdout.Length is < 2 or > PilotTransportRequest.ResponseByteLimit)
        {
            var error = new DomainException(ErrorCode.PilotTransportResponseInvalid);
            error.Data["TransportExitCode"] = exitCode;
            error.Data["TransportStdoutBytes"] = stdout.Length;
            error.Data["TransportStderrBytes"] = stderr.Length;
            var reason = BlockedReason(exitCode, stdout, stderr);
            if (reason is not null)
            {
                error.Data["TransportBlockedReason"] = reason;
            }

            throw error;
        }

        try
        {
            using var document = JsonDocument.Parse(Utf8.GetString(stdout), new JsonDocumentOptions { MaxDepth = 8 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
            }

            return document.RootElement.GetRawText();
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException)
        {
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
        }
    }

    // Diagnostic only: a rejected response stays rejected. Never expose arbitrary stdout,
    // stderr, candidate text, paths or exception messages in activity or reports.
    private static string? BlockedReason(int exitCode, byte[] stdout, byte[] stderr)
    {
        if (exitCode != 2 || stderr.Length != 0 || stdout.Length is < 2 or > PilotTransportRequest.ResponseByteLimit)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(Utf8.GetString(stdout), new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 5 ||
                !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String ||
                status.GetString() != "BLOCKED" ||
                !root.TryGetProperty("reason", out var value) || value.ValueKind != JsonValueKind.String ||
                !new[] { "executionEnabled", "runtimeQualified", "generatedArtifactVerified" }.All(key =>
                    root.TryGetProperty(key, out var flag) && flag.ValueKind == JsonValueKind.False))
            {
                return null;
            }

            var reason = value.GetString();
            return reason is { Length: >= 3 and <= 90 } &&
                reason.All(c => c is >= 'A' and <= 'Z' or '_') &&
                new[] { "QUALIFICATION_", "CANDIDATE_", "PILOT_", "EVALUATION_" }.Any(prefix =>
                    reason.StartsWith(prefix, StringComparison.Ordinal)) ? reason : null;
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException)
        {
            return null;
        }
    }

    internal static async Task WaitWorkersAsync(IEnumerable<Task> workers, CancellationToken cancellation)
    {
        var pending = workers.ToList();
        while (pending.Count != 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var next = await Task.WhenAny(pending).WaitAsync(cancellation);
            await next;
            pending.Remove(next);
        }

        cancellation.ThrowIfCancellationRequested();
    }
}
