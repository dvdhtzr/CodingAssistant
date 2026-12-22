using System.Net;
using System.Text;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class ModelTimeoutTests
{
    private const string Model = "qwen2.5-coder:14b";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void A_model_request_may_take_thirty_minutes_by_default()
    {
        var options = new OllamaTransportOptions();

        Assert.Equal(TimeSpan.FromMinutes(30), options.RequestTimeout);
        Assert.True(options.EngineerInvocationTimeout > options.RequestTimeout);
    }

    [Theory]
    [InlineData(5_000, true)]
    [InlineData(20, false)]
    public async Task Chat_client_waits_for_the_configured_time(int timeoutMilliseconds, bool answered)
    {
        using var handler = new SlowHandler();
        var options = new OllamaTransportOptions { RequestTimeout = TimeSpan.FromMilliseconds(timeoutMilliseconds) };
        using var client = new OllamaChatClientFactory(NullLoggerFactory.Instance, () => handler, options)
            .Create(Model, AgentPurpose.TechnicalLead);

        await RequireOutcomeAsync(answered, () => client.GetResponseAsync(
            [new ChatMessage(ChatRole.System, "policy"), new ChatMessage(ChatRole.User, "task")], cancellationToken: Token));
    }

    [Theory]
    [InlineData(5_000, true)]
    [InlineData(20, false)]
    public async Task Engineer_transport_waits_for_the_configured_time(int timeoutMilliseconds, bool answered)
    {
        using var handler = new SlowHandler();
        var options = new OllamaTransportOptions { RequestTimeout = TimeSpan.FromMilliseconds(timeoutMilliseconds) };
        var transport = new OllamaEngineerRoundTransport(handler, options);

        await RequireOutcomeAsync(answered, () => transport.SendAsync(Model,
            [new("system", "policy"), new("user", "task")], streaming: false, nativeMode: true, advertiseTools: false, Token));
    }

    private static async Task RequireOutcomeAsync(bool answered, Func<Task> send)
    {
        if (answered)
        {
            await send();
            return;
        }

        var error = await Assert.ThrowsAsync<DomainException>(send);
        Assert.Equal(ErrorCode.LocalModelUnavailable, error.Error);
    }

    /// <summary>Answers after a short pause, like a model that is still loading.</summary>
    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"done":true,"done_reason":"stop","message":{"role":"assistant","content":"{}"}}""",
                    Encoding.UTF8, "application/json"),
            };
        }
    }
}
