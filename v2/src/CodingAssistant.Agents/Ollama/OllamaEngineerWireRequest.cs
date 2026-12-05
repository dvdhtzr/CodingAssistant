using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Inference;

namespace CodingAssistant.Agents.Ollama;

// Constructed by a future admitted host loop; never deserialized from an external caller.
internal sealed record OllamaEngineerWireMessage(string Role, string Content,
    OllamaNativeCall? Call = null, string? ToolName = null);

/// <summary>Bounded SE-only protocol serialization. Does not grant authority or select a mode.
/// Native mode omits JSON format for compatibility testing; final text still requires SE validation.</summary>
internal static class OllamaEngineerWireRequest
{
    internal static string Build(string model, IReadOnlyList<OllamaEngineerWireMessage> messages,
        bool streaming, bool nativeMode, bool advertiseTools)
    {
        ModelName.Require(model);
        if ((!streaming && !nativeMode) || (advertiseTools && !nativeMode) ||
            messages.Count is < 1 or > 35 || messages[0].Role != "system" ||
            string.IsNullOrWhiteSpace(messages[0].Content))
        {
            throw Invalid();
        }

        var wire = new List<object>(messages.Count);
        var characters = 0;
        var toolBytes = 0;
        var calls = 0;
        var seenCalls = new HashSet<(string Name, string Argument)>();
        OllamaNativeCall? pending = null;
        foreach (var message in messages)
        {
            if (message.Content.Length > 18_000)
            {
                throw Invalid();
            }

            characters += message.Content.Length;
            if (pending is not null)
            {
                if (message.Role != "tool" || message.ToolName != pending.Name || message.Call is not null ||
                    string.IsNullOrWhiteSpace(message.Content))
                {
                    throw Invalid();
                }

                var size = Encoding.UTF8.GetByteCount(message.Content);
                toolBytes += size;
                if (size > 16 * 1024 || toolBytes > 32 * 1024)
                {
                    throw Invalid();
                }

                wire.Add(new { role = "tool", tool_name = pending.Name, content = message.Content });
                pending = null;
            }
            else if (message.Call is { } call)
            {
                if (!nativeMode || message.Role != "assistant" || message.ToolName is not null ||
                    !string.IsNullOrWhiteSpace(message.Content) || ++calls > 2 ||
                    !seenCalls.Add((call.Name, call.Argument)))
                {
                    throw Invalid();
                }

                var encoded = OllamaNativeToolContract.Encode(call);
                characters += JsonSerializer.Serialize(encoded).Length;
                wire.Add(new { role = "assistant", content = message.Content, tool_calls = new[] { encoded } });
                pending = call;
            }
            else
            {
                if (message.Role is not ("system" or "user" or "assistant") || message.ToolName is not null)
                {
                    throw Invalid();
                }

                wire.Add(new { role = message.Role, content = message.Content });
            }

            if (characters > 58_000)
            {
                throw Invalid();
            }
        }

        if (pending is not null || (calls == 2 && advertiseTools))
        {
            throw Invalid();
        }

        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["stream"] = streaming,
            ["think"] = false,
            ["messages"] = wire,
            ["options"] = new { temperature = 0.2, num_predict = 8000, num_ctx = 16384 },
        };
        if (!nativeMode)
        {
            body["format"] = "json";
        }

        if (advertiseTools)
        {
            body["tools"] = OllamaNativeToolContract.Definitions();
        }

        return JsonSerializer.Serialize(body);
    }

    private static DomainException Invalid() => new(ErrorCode.InvalidInput);
}
