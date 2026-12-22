using System.Net;
using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Agents.Ollama;

/// <summary>AK1 loopback embedding adapter, available only through the host-owned application port.</summary>
internal sealed class OllamaKnowledgeEmbedding(InferenceGate gate, IModelCatalog catalog, HttpMessageHandler? handler = null)
    : IKnowledgeEmbedding
{
    internal const int MaximumInputCharacters = 4_800;

    public async Task<KnowledgeEmbeddingResult> EmbedAsync(ProjectId projectId, string requestId,
        string input, string inputSha256, string model, string modelDigest,
        Func<CancellationToken, Task> requireCurrent, CancellationToken cancellation)
    {
        _ = ProjectId.Parse(projectId.Value);
        _ = HexId.Require(requestId);
        _ = Sha256Hex.Parse(modelDigest);
        ValidateInput(model, input);
        if (Sha256Hex.Of(input).Value != inputSha256)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        // This callback must be implemented by the host-owned knowledge approval store.
        // A lease is capacity and evidence, not authorization to retrieve or disclose content.
        await requireCurrent(cancellation);
        await using var session = await gate.BeginAsync(new InferenceRequest(projectId, AgentRole.SolutionArchitect,
            "knowledge:" + requestId, inputSha256, model), cancellation);
        var before = await catalog.DigestAsync(model, cancellation);
        if (before != modelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        await requireCurrent(cancellation);
        var (vector, _) = await RequestAsync(model, input, handler, cancellation);
        var after = await catalog.DigestAsync(model, cancellation);
        if (after != modelDigest)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        await requireCurrent(cancellation);
        cancellation.ThrowIfCancellationRequested();
        // The knowledge-specific lease binds the canonical vector that will be persisted, not a chat reply.
        var vectorSha256 = KnowledgeIndexProtocol.VectorHash(vector);
        await session.CompleteAsync(new ResponseObservation(before, after, vectorSha256));
        return new(vector, session.Lease.Id, modelDigest, inputSha256, vectorSha256);
    }

    internal static async Task<(IReadOnlyList<float> Vector, string ResponseSha256)> RequestAsync(string model,
        string input, HttpMessageHandler? handler, CancellationToken cancellation)
    {
        ValidateInput(model, input);
        using var client = new HttpClient(handler ?? new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
        }, disposeHandler: handler is null)
        {
            BaseAddress = OllamaChatClient.Endpoint,
            Timeout = TimeSpan.FromMinutes(2),
            MaxResponseContentBufferSize = 256 * 1024,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("api/embed", UriKind.Relative))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { model, input, truncate = false }),
                Encoding.UTF8, "application/json"),
        };

        try
        {
            using var response = await client.SendAsync(request, cancellation);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new DomainException(ErrorCode.ModelNotInstalled);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            var payload = await response.Content.ReadAsStringAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            return (ReadResponse(model, payload), Sha256Hex.Of(payload).Value);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new DomainException(ErrorCode.LocalModelUnavailable, exception);
        }
    }

    private static void ValidateInput(string model, string input)
    {
        _ = ModelName.Require(model);
        if (string.IsNullOrWhiteSpace(input) || input.Length > MaximumInputCharacters)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        try
        {
            _ = new UTF8Encoding(false, true).GetByteCount(input);
        }
        catch (EncoderFallbackException)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    internal static IReadOnlyList<float> ReadResponse(string model, string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Count(p => p.NameEquals("model")) != 1 ||
                root.EnumerateObject().Count(p => p.NameEquals("embeddings")) != 1 ||
                !root.TryGetProperty("model", out var returnedModel) ||
                returnedModel.ValueKind != JsonValueKind.String || returnedModel.GetString() != model ||
                !root.TryGetProperty("embeddings", out var rows) ||
                rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var row = rows[0];
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() is < 1 or > KnowledgeRanking.MaximumDimensions)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var vector = new List<float>(row.GetArrayLength());
            foreach (var element in row.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Number || !element.TryGetSingle(out var value) || !float.IsFinite(value))
                {
                    throw new DomainException(ErrorCode.ModelOutputRejected);
                }

                vector.Add(value);
            }

            if (vector.All(value => value == 0))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            return vector.AsReadOnly();
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }
}
