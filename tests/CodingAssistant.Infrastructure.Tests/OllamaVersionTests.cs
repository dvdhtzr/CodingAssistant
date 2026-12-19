using System.Net;
using System.Text;
using CodingAssistant.Infrastructure.Ollama;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class OllamaVersionTests
{
    [Theory]
    [InlineData("""{"version":"0.99.0"}""", "0.99.0")]
    [InlineData("""{"version":"0.99.0-rc1"}""", "0.99.0-rc1")]
    [InlineData("""{"version":"0.99.0","version":"0.99.1"}""", null)]
    [InlineData("""{"version":"https://private"}""", null)]
    [InlineData("""{"version":123}""", null)]
    [InlineData("{}", null)]
    [InlineData("invalid", null)]
    public async Task Provider_version_is_bounded_exact_and_loopback_only(string json, string? expected)
    {
        using var handler = new Fixture(json);
        var catalog = new OllamaModelCatalog(handler);
        Assert.Equal(expected, await catalog.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new Uri("http://127.0.0.1:11434/api/version"), handler.RequestUri);
    }

    [Fact]
    public async Task Oversized_version_response_does_not_admit_mode()
    {
        using var handler = new Fixture(new string('x', 4097));
        Assert.Null(await new OllamaModelCatalog(handler).ReadAsync(TestContext.Current.CancellationToken));
    }

    private sealed class Fixture(string json) : HttpMessageHandler
    {
        internal Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
