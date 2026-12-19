using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace CodingAssistant.Agents.Tests;

/// <summary>Exact pinned MAF compatibility check. No model, callable function, host dispatch or persistence.</summary>
public sealed class MafNativeProtocolCompatibilityTests
{
    [Fact]
    public async Task Explicit_native_rounds_cross_maf_without_automatic_function_invocation()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var client = new NativeFixtureClient();
        AIAgent agent = new ChatClientAgent(client, new ChatClientAgentOptions
        {
            Name = "SoftwareEngineer",
            ChatOptions = new ChatOptions { Instructions = "Host-owned fixture policy" },
            // The host loop must own every provider request, tool admission and continuation.
            UseProvidedChatClientAsIs = true,
        });
        ChatMessage[] initial = [new(ChatRole.User, "Fixture task")];
        var first = await agent.RunAsync(initial, cancellationToken: cancellation);
        Assert.Equal(1, client.Calls);
        var call = Assert.Single(first.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>());
        Assert.Equal("host-fixture-call", call.CallId);
        Assert.Equal("atlas_find_symbols", call.Name);
        Assert.NotNull(call.Arguments);
        Assert.Equal("fixture", Assert.IsType<string>(call.Arguments["query"]));
        Assert.True(string.IsNullOrEmpty(first.Text));

        // The fixture host supplies the result explicitly; there is no callable
        // AIFunction in MAF and no extra provider request within either run.
        ChatMessage[] continuation =
        [
            .. initial,
            new(ChatRole.Assistant, [call]),
            new(ChatRole.Tool, [new FunctionResultContent(call.CallId, "{\"resultCount\":0}")]),
        ];
        var final = await agent.RunAsync(continuation, cancellationToken: cancellation);
        Assert.Equal(2, client.Calls);
        Assert.Equal("{}", final.Text);
        Assert.Empty(final.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>());
    }

    private sealed class NativeFixtureClient : IChatClient
    {
        internal int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.True(options?.Tools is null or { Count: 0 });
            var history = messages.ToArray();
            var instructions = options?.Instructions ?? history.FirstOrDefault(message => message.Role == ChatRole.System)?.Text;
            Assert.Equal("Host-owned fixture policy", instructions);
            switch (++Calls)
            {
                case 1:
                    Assert.Empty(history.SelectMany(message => message.Contents).OfType<FunctionCallContent>());
                    return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                        [new FunctionCallContent("host-fixture-call", "atlas_find_symbols",
                            new Dictionary<string, object?> { ["query"] = "fixture" })])));
                case 2:
                    var assistant = Assert.Single(history, message => message.Role == ChatRole.Assistant);
                    var call = Assert.Single(assistant.Contents.OfType<FunctionCallContent>());
                    var tool = Assert.Single(history, message => message.Role == ChatRole.Tool);
                    var result = Assert.Single(tool.Contents.OfType<FunctionResultContent>());
                    Assert.Equal(call.CallId, result.CallId);
                    Assert.Equal("{\"resultCount\":0}", Assert.IsType<string>(result.Result));
                    return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}")));
                default:
                    throw new InvalidOperationException("Unexpected hidden provider request.");
            }
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
