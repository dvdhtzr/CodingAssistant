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
            throw new DomainException(ErrorCode.PilotTransportResponseInvalid);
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
