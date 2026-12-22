using System.Net;
using System.Text;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;

namespace CodingAssistant.Agents.Ollama;

/// <summary>Isolated transport primitive for AO3 protocol tests. No registration or production callers.
/// The eventual MAF adapter must establish exact host admission before using this transport.</summary>
internal sealed class OllamaEngineerRoundTransport(HttpMessageHandler? handler = null,
    OllamaTransportOptions? options = null)
{
    internal async Task<OllamaRoundResult> SendAsync(string model, IReadOnlyList<OllamaEngineerWireMessage> messages,
        bool streaming, bool nativeMode, bool advertiseTools, CancellationToken cancellation,
        LiveInferenceSnapshots.Round? observation = null, Action<OllamaRoundMetadata>? observeMetadata = null,
        Action<string>? completedRequest = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var body = OllamaEngineerWireRequest.Build(model, messages, streaming, nativeMode, advertiseTools);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(options?.RequestTimeout ?? OllamaTransportOptions.DefaultRequestTimeout);
        using var client = new HttpClient(handler ?? new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
        }, disposeHandler: handler is null)
        {
            BaseAddress = OllamaChatClient.Endpoint,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("api/chat", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        OllamaRoundResult? result = null;
        int? status = null;
        var outcome = "RequestFailed";
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            status = (int)response.StatusCode;
            outcome = "HttpError";
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new DomainException(ErrorCode.ModelNotInstalled);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new DomainException(OllamaErrorReply.Code(await OllamaErrorReply.ReadAsync(response.Content, deadline.Token)));
            }

            outcome = "AnswerRejected";
            var expectedType = streaming ? "application/x-ndjson" : "application/json";
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, expectedType, StringComparison.OrdinalIgnoreCase) ||
                (response.Content.Headers.ContentLength is { } length &&
                    length > (streaming ? OllamaBoundedRoundReader.MaximumWireBytes : OllamaNativeRound.MaximumAnswerBytes)))
            {
                throw OllamaNativeRound.Rejected();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            result = await OllamaBoundedRoundReader.ReadAsync(stream, streaming, advertiseTools, deadline.Token, observation);
            outcome = result.ToolCall is null ? "AnswerReturned" : "NativeToolReturned";
            if (completedRequest is not null &&
                (long)Encoding.UTF8.GetByteCount(body) + Encoding.UTF8.GetByteCount(result.Answer ?? "") +
                    Encoding.UTF8.GetByteCount(result.ToolCall?.Argument ?? "") <= 256 * 1024)
            {
                try
                {
                    // Same already-prepared body reference; no second raw buffer or raw NDJSON capture.
                    completedRequest(body);
                }
                catch (Exception)
                {
                    // Optional recording cannot change the inference outcome.
                }
            }

            return result;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            outcome = cancellation.IsCancellationRequested ? "Cancelled" : "RequestFailed";
            cancellation.ThrowIfCancellationRequested();
            throw new DomainException(ErrorCode.LocalModelUnavailable, error);
        }
        finally
        {
            if (observeMetadata is not null)
            {
                try
                {
                    observeMetadata(new OllamaRoundMetadata([.. messages.Select(m => new OllamaMessageMetadata(m.Role, m.Content.Length))],
                        Encoding.UTF8.GetByteCount(body), outcome, status, result?.Completion)
                    {
                        Wire = result is null ? null : new OllamaWireMetadata(streaming, result.WireBytes, result.Frames, result.AnswerCharacters),
                    });
                }
                catch (Exception)
                {
                    // Optional metadata never changes the transport outcome.
                }
            }
        }
    }
}
