using System.Net;
using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;

namespace CodingAssistant.Infrastructure.Ollama;

/// <summary>
/// Lists models downloaded to the local Ollama server (ported from v1
/// <c>LocalOllamaModelCatalog</c>). Fixed IPv4 loopback address; no proxy, redirects,
/// cookies or cloud fallback. Cloud-proxied tags and entries without a local size are ignored.
/// </summary>
internal sealed class OllamaModelCatalog(HttpMessageHandler? handler = null) : IModelCatalog, ILocalOllamaVersion
{
    public static readonly Uri Endpoint = new("http://127.0.0.1:11434/");
    private const int MaxResponseBytes = 200_000;
    private const int MaxModels = 512;

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
        ParseTags(await ReadTagsAsync(cancellation));

    public async Task<string?> DigestAsync(string model, CancellationToken cancellation)
    {
        try
        {
            return ExactDigest(await ReadTagsAsync(cancellation), model);
        }
        catch (DomainException)
        {
            cancellation.ThrowIfCancellationRequested();
            return null; // Missing catalog evidence never blocks source-only work (v1 ObserveDigestAsync).
        }
    }

    /// <summary>
    /// The one unambiguous 64-hex digest of the exactly named, locally sized model (v1 <c>RequireExactDigest</c>), or
    /// null. An inventory observation, not proof of which model produced historical source.
    /// </summary>
    public static string? ExactDigest(string json, string model)
    {
        if (!ModelName.IsValidLocal(model) || json.Length > MaxResponseBytes)
        {
            return null;
        }

        try
        {
            using var parsed = JsonDocument.Parse(json);
            var models = parsed.RootElement.GetProperty("models");
            if (models.ValueKind != JsonValueKind.Array || models.GetArrayLength() > MaxModels)
            {
                return null;
            }

            string? digest = null;
            foreach (var item in models.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("name", out var name) ||
                    name.ValueKind != JsonValueKind.String || name.GetString() != model)
                {
                    continue;
                }

                if (digest is not null || !item.TryGetProperty("size", out var size) || !size.TryGetInt64(out var bytes) ||
                    bytes <= 0 || !item.TryGetProperty("digest", out var hash) || hash.ValueKind != JsonValueKind.String ||
                    !Domain.Primitives.Sha256Hex.IsValid(hash.GetString()))
                {
                    return null; // Ambiguous or malformed evidence.
                }

                digest = hash.GetString();
            }

            return digest;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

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
        catch (JsonException exception)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable, exception);
        }
    }

    public async Task<string?> ReadAsync(CancellationToken cancellation)
    {
        try
        {
            var json = await ReadLocalAsync("api/version", 4096, cancellation);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return EngineerProtocolQualification.IsVersion(version.GetString()) ? version.GetString() : null;
        }
        catch (Exception error) when (error is DomainException or JsonException)
        {
            cancellation.ThrowIfCancellationRequested();
            return null;
        }
    }

    private Task<string> ReadTagsAsync(CancellationToken cancellation) =>
        ReadLocalAsync("api/tags", MaxResponseBytes, cancellation);

    private async Task<string> ReadLocalAsync(string path, int maximumBytes, CancellationToken cancellation)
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
            MaxResponseContentBufferSize = maximumBytes,
        };
        try
        {
            using var response = await client.GetAsync(new Uri(path, UriKind.Relative), cancellation);
            return response.StatusCode == HttpStatusCode.OK
                ? await response.Content.ReadAsStringAsync(cancellation)
                : throw new DomainException(ErrorCode.LocalModelUnavailable);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new DomainException(ErrorCode.LocalModelUnavailable, exception);
        }
    }
}
