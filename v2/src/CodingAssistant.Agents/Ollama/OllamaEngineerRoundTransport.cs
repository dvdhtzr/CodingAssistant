using System.Net;
using System.Text;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;

namespace CodingAssistant.Agents.Ollama;

/// <summary>Isolated transport primitive for AO3 protocol tests. No registration or production callers.
/// The eventual MAF adapter must establish exact host admission before using this transport.</summary>
internal sealed class OllamaEngineerRoundTransport(HttpMessageHandler? handler = null)
{
    internal async Task<OllamaRoundResult> SendAsync(string model, IReadOnlyList<OllamaEngineerWireMessage> messages,
        bool streaming, bool nativeMode, bool advertiseTools, CancellationToken cancellation,
        LiveInferenceSnapshots.Round? observation = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var body = OllamaEngineerWireRequest.Build(model, messages, streaming, nativeMode, advertiseTools);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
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
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new DomainException(ErrorCode.ModelNotInstalled);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            var expectedType = streaming ? "application/x-ndjson" : "application/json";
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, expectedType, StringComparison.OrdinalIgnoreCase) ||
                (response.Content.Headers.ContentLength is { } length &&
                    length > (streaming ? OllamaBoundedRoundReader.MaximumWireBytes : OllamaNativeRound.MaximumAnswerBytes)))
            {
                throw OllamaNativeRound.Rejected();
            }

            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            return await OllamaBoundedRoundReader.ReadAsync(stream, streaming, advertiseTools, deadline.Token, observation);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
    }
}
