using System.Net;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Inference;

namespace CodingAssistant.Infrastructure.Ollama;

/// <summary>
/// Lists models downloaded to the local Ollama server (ported from v1
/// <c>LocalOllamaModelCatalog</c>). Fixed IPv4 loopback address; no proxy, redirects,
/// cookies or cloud fallback. Cloud-proxied tags and entries without a local size are ignored.
/// </summary>
internal sealed class OllamaModelCatalog(HttpMessageHandler? handler = null) : IModelCatalog
{
    public static readonly Uri Endpoint = new("http://127.0.0.1:11434/");
    private const int MaxResponseBytes = 200_000;
    private const int MaxModels = 512;

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
        ParseTags(await ReadTagsAsync(cancellation));

    public static IReadOnlyList<string> ParseTags(string json)
    {
        try
        {
            using var parsed = JsonDocument.Parse(json);
            if (!parsed.RootElement.TryGetProperty("models", out var models) ||
                models.ValueKind != JsonValueKind.Array || models.GetArrayLength() > MaxModels)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var item in models.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
                    item.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number &&
                    size.TryGetInt64(out var bytes) && bytes > 0 &&
                    ModelName.IsValidLocal(name.GetString()))
                {
                    found.Add(name.GetString()!);
                }
            }

            return [.. found];
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
    }

    private async Task<string> ReadTagsAsync(CancellationToken cancellation)
    {
        using var client = new HttpClient(handler ?? new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
        }, disposeHandler: handler is null)
        {
            BaseAddress = Endpoint,
            Timeout = TimeSpan.FromSeconds(5),
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
        try
        {
            using var response = await client.GetAsync(new Uri("api/tags", UriKind.Relative), cancellation);
            return response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadAsStringAsync(cancellation)
                : throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
    }
}
