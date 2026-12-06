using System.Text;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;

namespace CodingAssistant.Agents.Ollama;

/// <summary>Model-free wire boundary for the separately admitted AO3 transport.
/// No HTTP client, mode registration, tool invocation or live content delivery here.</summary>
internal static class OllamaBoundedRoundReader
{
    internal const int MaximumWireBytes = 2 * 1024 * 1024;
    internal const int MaximumFrameBytes = 64 * 1024;
    internal const int MaximumFrames = 8192;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static async Task<OllamaRoundResult> ReadAsync(Stream stream, bool streaming, bool nativeAllowed,
        CancellationToken cancellation, LiveInferenceSnapshots.Round? observation = null)
    {
        var round = new OllamaNativeRound(nativeAllowed);
        var limit = streaming ? MaximumFrameBytes : OllamaNativeRound.MaximumAnswerBytes;
        var frame = new byte[limit];
        var buffer = new byte[4096];
        var length = 0;
        var bytes = 0;
        var frames = 0;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        try
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (streaming && frames > 0)
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(30));
                }

                var count = await stream.ReadAsync(buffer.AsMemory(), idle.Token);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0)
                {
                    break;
                }

                bytes += count;
                if (bytes > (streaming ? MaximumWireBytes : limit))
                {
                    throw OllamaNativeRound.Rejected();
                }

                for (var offset = 0; offset < count; offset++)
                {
                    var value = buffer[offset];
                    if (streaming && value == (byte)'\n')
                    {
                        AcceptFrame();
                        continue;
                    }

                    if (length == limit)
                    {
                        throw OllamaNativeRound.Rejected();
                    }

                    frame[length++] = value;
                }

                observation?.Progress(bytes, frames, round.ContentCharacters);
            }

            if (length != 0)
            {
                AcceptFrame();
            }

            cancellation.ThrowIfCancellationRequested();
            var result = round.Finish(bytes, frames);
            observation?.Progress(bytes, frames, round.ContentCharacters);
            return result;
        }
        catch (DecoderFallbackException)
        {
            throw OllamaNativeRound.Rejected();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        void AcceptFrame()
        {
            var text = StrictUtf8.GetString(frame, 0, length);
            length = 0;
            if (streaming && string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (++frames > (streaming ? MaximumFrames : 1))
            {
                throw OllamaNativeRound.Rejected();
            }

            round.Accept(text);
        }
    }
}
