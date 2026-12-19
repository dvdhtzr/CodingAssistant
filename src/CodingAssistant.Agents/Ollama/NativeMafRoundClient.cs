using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using Microsoft.Extensions.AI;

namespace CodingAssistant.Agents.Ollama;

/// <summary>Host-correlated history; the ID is a lease-derived host ID, not an Ollama field.</summary>
internal sealed record NativeMafMessage(OllamaEngineerWireMessage Wire, string? HostCallId = null)
{
    internal ChatMessage ToMessage() => Wire.Role switch
    {
        "user" => new ChatMessage(ChatRole.User, Wire.Content),
        "assistant" when Wire.Call is { } call && HostCallId is { } id =>
            new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(id, call.Name,
                new Dictionary<string, object?> { [call.ArgumentName] = call.Argument })]),
        "assistant" => new ChatMessage(ChatRole.Assistant, Wire.Content),
        "tool" when HostCallId is { } id =>
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent(id, Wire.Content)]),
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    internal bool Matches(ChatMessage message)
    {
        if (message.Role.Value != Wire.Role)
        {
            return false;
        }

        if (Wire.Call is { } call)
        {
            return message.Contents.Count == 1 && message.Contents[0] is FunctionCallContent actual &&
                actual.CallId == HostCallId && actual.Name == call.Name &&
                actual.Arguments is { Count: 1 } arguments &&
                arguments.TryGetValue(call.ArgumentName, out var value) && value is string text && text == call.Argument;
        }

        if (Wire.Role == "tool")
        {
            return message.Contents.Count == 1 && message.Contents[0] is FunctionResultContent result &&
                result.CallId == HostCallId && result.Result is string text && text == Wire.Content;
        }

        return message.Contents.Count == 1 && message.Contents[0] is TextContent content && content.Text == Wire.Content;
    }
}

/// <summary>One admitted MAF call, with no callable functions or automatic dispatch.
/// Verifies that MAF actually passed the exact host-approved typed conversation before serialization.</summary>
internal sealed class NativeMafRoundClient(OllamaEngineerRoundTransport transport, string model, string instructions,
    IReadOnlyList<NativeMafMessage> history, string hostCallId, bool streaming, bool nativeMode, bool advertiseTools, LiveInferenceSnapshots.Round? observation = null,
    bool observeMetadata = false, bool capturePreparedRequest = false) : IChatClient
{
    private int _sent;
    private string? _preparedRequest;

    internal string? TakePreparedRequest() => Interlocked.Exchange(ref _preparedRequest, null);
    internal OllamaRoundResult? Result { get; private set; }
    internal OllamaRoundMetadata? Metadata { get; private set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _sent, 1) != 0 || options?.Tools is { Count: > 0 })
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var actual = messages.ToArray();
        var system = actual.FirstOrDefault()?.Role == ChatRole.System ? actual[0] : null;
        if ((system is null && options?.Instructions != instructions) ||
            (system is not null && (system.Contents.Count != 1 || system.Text != instructions)) ||
            (!string.IsNullOrWhiteSpace(options?.Instructions) && options.Instructions != instructions))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var offset = system is null ? 0 : 1;
        if (actual.Length - offset != history.Count ||
            history.Where((entry, i) => !entry.Matches(actual[i + offset])).Any())
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        OllamaEngineerWireMessage[] wire = [new("system", instructions), .. history.Select(entry => entry.Wire)];
        var result = await transport.SendAsync(model, wire, streaming, nativeMode, advertiseTools, cancellationToken, observation,
            observeMetadata ? metadata => Metadata = metadata : null,
            capturePreparedRequest ? body => _preparedRequest = body : null);
        Result = result;
        var message = result.ToolCall is { } call
            ? new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(hostCallId, call.Name,
                new Dictionary<string, object?> { [call.ArgumentName] = call.Argument })])
            : new ChatMessage(ChatRole.Assistant, result.Answer ?? throw OllamaNativeRound.Rejected());
        return new ChatResponse(message);
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("The bounded provider reader owns streaming; MAF sees only completed rounds.");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
        _ = TakePreparedRequest();
    }
}
