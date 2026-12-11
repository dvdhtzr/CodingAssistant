using System.Net;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Agents.Tests;

public sealed class KnowledgeEmbeddingTransportTests
{
    private const string Model = "nomic-embed-text:v1.5";
    private const string Response = """{"model":"nomic-embed-text:v1.5","embeddings":[[0.25,-0.5,0.75]]}""";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Embedding_request_uses_fixed_loopback_no_truncation_and_exact_input()
    {
        using var handler = new OllamaChatClientTests.RecordingHandler(HttpStatusCode.OK, Response);
        var result = await OllamaKnowledgeEmbedding.RequestAsync(Model, "project requirements", handler, Token);

        Assert.Equal(new Uri("http://127.0.0.1:11434/api/embed"), handler.Uri);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal(Model, body.RootElement.GetProperty("model").GetString());
        Assert.Equal("project requirements", body.RootElement.GetProperty("input").GetString());
        Assert.False(body.RootElement.GetProperty("truncate").GetBoolean());
        Assert.Equal(new[] { 0.25f, -0.5f, 0.75f }, result.Vector);
        Assert.Equal(Sha256Hex.Of(Response).Value, result.ResponseSha256);
    }

    [Theory]
    [InlineData("""{"model":"other","embeddings":[[1,2]]}""")]
    [InlineData("""{"model":"nomic-embed-text:v1.5","embeddings":[[0,0]]}""")]
    [InlineData("""{"model":"nomic-embed-text:v1.5","embeddings":[[1],[2]]}""")]
    [InlineData("""{"model":"nomic-embed-text:v1.5","embeddings":[[1,"bad"]]}""")]
    [InlineData("""{"model":"nomic-embed-text:v1.5","embeddings":[[1e100]]}""")]
    [InlineData("""{"model":"nomic-embed-text:v1.5","embeddings":[[1]],"embeddings":[[2]]}""")]
    [InlineData("not JSON")]
    public void Invalid_responses_fail_closed(string payload) =>
        Assert.Equal(ErrorCode.ModelOutputRejected, Assert.Throws<DomainException>(() =>
            OllamaKnowledgeEmbedding.ReadResponse(Model, payload)).Error);

    [Fact]
    public async Task Remote_models_and_oversized_input_are_rejected_before_transport()
    {
        using var handler = new OllamaChatClientTests.RecordingHandler(HttpStatusCode.OK, Response);
        await Assert.ThrowsAsync<DomainException>(() => OllamaKnowledgeEmbedding.RequestAsync("remote/model", "text", handler, Token));
        await Assert.ThrowsAsync<DomainException>(() => OllamaKnowledgeEmbedding.RequestAsync(Model,
            new string('a', OllamaKnowledgeEmbedding.MaximumInputCharacters + 1), handler, Token));
        Assert.Null(handler.Uri);
    }

    [Fact]
    public async Task Missing_model_is_not_pulled_or_substituted()
    {
        using var handler = new OllamaChatClientTests.RecordingHandler(HttpStatusCode.NotFound, "{}");
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            OllamaKnowledgeEmbedding.RequestAsync(Model, "text", handler, Token));
        Assert.Equal(ErrorCode.ModelNotInstalled, error.Error);
    }
}
