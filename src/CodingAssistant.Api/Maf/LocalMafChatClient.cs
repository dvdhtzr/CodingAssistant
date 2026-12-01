using System.Net;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace CodingAssistant.Api;

/// <summary>
/// A deliberately small, non-streaming IChatClient adapter for actual MAF
/// ChatClientAgent invocations. The only transport is pinned IPv4 loopback
/// Ollama; no proxy, redirects, tools, cloud fallback or executable access.
/// </summary>
public sealed class LocalMafChatClient(string model, MafAgentPurpose purpose)
    : IChatClient
{
    private static readonly Uri Ollama = new("http://127.0.0.1:11434/");

    // Internal diagnostic observer, unset for ordinary production clients.
    // Only fixed settings, bounded completion metadata and transport status
    // are exposed; no prompts, output text, credentials or reasoning.
    internal Action<LocalMafTransportObservation>? QualificationObserver { get; init; }

    internal static LocalMafCompletionMetadata ReadQualificationMetadata(string payload)
    {
        try
        {
            using var json=JsonDocument.Parse(payload);
            var root=json.RootElement;
            if(root.ValueKind!=JsonValueKind.Object)return new(null,null,null,null,null,null);
            long? Number(string key)=>root.TryGetProperty(key,out var n)&&
                n.ValueKind==JsonValueKind.Number&&n.TryGetInt64(out var value)&&value>=0?value:null;
            var reason=root.TryGetProperty("done_reason",out var done)&&done.ValueKind==JsonValueKind.String
                ? done.GetString() switch {"stop"=>"stop","length"=>"length",_=>"other"}:null;
            return new(reason,Number("prompt_eval_count"),Number("eval_count"),Number("load_duration"),
                Number("total_duration"),Number("eval_duration"));
        }
        catch(JsonException){return new(null,null,null,null,null,null);}
    }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (!LocalInterviewModel.AllowedModel(model))
            throw new StoreFailure("INVALID_MODEL");
        if (options?.Tools is { Count: > 0 })
            throw new StoreFailure("INVALID_INPUT"); // Planning agents have no tools.
        var history = messages.ToArray();
        if (history.Length is < 1 or > 35 ||
            history.Any(m => m.Role.Value is not ("system" or "user" or "assistant")))
            throw new StoreFailure("INVALID_INPUT");
        var conversation = history.Select(message => (
            role: message.Role.Value, content: message.Text ?? string.Empty)).ToList();
        // Microsoft Agent Framework can express agent instructions via the
        // ChatOptions rather than an explicit system message. Never drop them.
        if (!string.IsNullOrWhiteSpace(options?.Instructions) &&
            !conversation.Any(item => item.role == "system" &&
                item.content == options.Instructions))
            conversation.Insert(0, (role: "system", content: options.Instructions));
        if (!conversation.Any(item => item.role == "system"))
            throw new StoreFailure("INVALID_INPUT");
        if (conversation.Any(x => x.content.Length > 18000) ||
            conversation.Sum(x => x.content.Length) > 58000)
            throw new StoreFailure("INVALID_INPUT");

        // MAF and direct Ollama must send the same schema. The previous MAF
        // transport silently excluded the choice property, so the Product
        // Owner could not return radio/checkbox answers to the UI.
        object? format = ResponseFormat(purpose);
        var maxTokens = purpose switch
        {
            MafAgentPurpose.Interview => 750,
            // Long, completed interviews need room for the final answer.
            // This caps generation; Ollama can stop earlier.
            MafAgentPurpose.Specification => 4800,
            MafAgentPurpose.TechnicalLead => 3500,
            MafAgentPurpose.SoftwareEngineer => 8000,
            MafAgentPurpose.QaEngineer => 2200,
            MafAgentPurpose.LeadSoftwareEngineer => 3500,
            _ => 1800
        };
        var chat = new
        {
            model,
            stream = false,
            think = false,
            format,
            messages = conversation.Select(item => new
            {
                role = item.role,
                content = item.content
            }).ToArray(),
            options = new
            {
                temperature = purpose == MafAgentPurpose.Architecture ? 0.15 : 0.2,
                num_predict = maxTokens,
                num_ctx = purpose is MafAgentPurpose.SoftwareEngineer or MafAgentPurpose.LeadSoftwareEngineer ? 16384 :
                    purpose == MafAgentPurpose.Specification ? 12288 : 8192
            }
        };

        using var handler = new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false
        };
        using var client = new HttpClient(handler)
        {
            BaseAddress = Ollama,
            Timeout = TimeSpan.FromMinutes(8),
            MaxResponseContentBufferSize = 130_000
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = new StringContent(JsonSerializer.Serialize(chat),
                Encoding.UTF8, "application/json")
        };
        // Acquire capacity before recording an actual transport request.
        using var slot=await LocalInferenceScheduler.Shared.AcquireAsync(cancellationToken,
            ()=>EngineeringProviderActivity.RecordQueued(model,purpose));
        cancellationToken.ThrowIfCancellationRequested();
        // The actual transport boundary, not an estimate of model progress.
        using var activity = EngineeringProviderActivity.StartProvider(model,purpose,
            cancellationToken);
        var diagnostic=QualificationObserver;
        long? sendStarted=null;
        int? httpStatus=null;
        string? transportFailure=null;
        LocalMafCompletionMetadata? completion=null;
        try
        {
            var observe=activity is not null && purpose==MafAgentPurpose.SoftwareEngineer;
            var before=observe?await ObserveDigestAsync(model,cancellationToken):null;
            if(diagnostic is not null)sendStarted=System.Diagnostics.Stopwatch.GetTimestamp();
            using var response = await client.SendAsync(request,
                HttpCompletionOption.ResponseContentRead, cancellationToken);
            if(diagnostic is not null)httpStatus=(int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new StoreFailure("MODEL_NOT_INSTALLED");
            if (!response.IsSuccessStatusCode)
                throw new StoreFailure("LOCAL_MODEL_UNAVAILABLE");
            var payload = await response.Content.ReadAsStringAsync(cancellationToken);
            if (payload.Length > 130_000)
                throw new StoreFailure("MODEL_OUTPUT_REJECTED");
            if(diagnostic is not null)completion=ReadQualificationMetadata(payload);
            try
            {
                var assistant=ReadAssistantContent(payload,purpose);
                var accepted = new ChatResponse(new ChatMessage(ChatRole.Assistant,assistant));
                var after=observe?await ObserveDigestAsync(model,cancellationToken):null;
                cancellationToken.ThrowIfCancellationRequested();
                activity?.Complete(before,after,observe?Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(assistant))).ToLowerInvariant():null);
                return accepted;
            }
            catch (StoreFailure error) when (
                (purpose is MafAgentPurpose.Specification or
                    MafAgentPurpose.SoftwareEngineer or MafAgentPurpose.LeadSoftwareEngineer or MafAgentPurpose.QaEngineer) &&
                (error.Code is "MODEL_OUTPUT_REJECTED" or "MODEL_THINKING_ONLY" or
                    "MODEL_OUTPUT_TRUNCATED"))
            {
                // Metadata only: no interview text, answer content, thinking,
                // credentials or full Ollama response is written to logs.
                Console.Error.WriteLine(
                    "Ollama " + purpose + " output: " +
                    SafeCompletionSummary(payload) + " result=" + error.Code);
                throw;
            }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                transportFailure="CANCELLED";
                throw new OperationCanceledException(cancellationToken);
            }
            transportFailure="LOCAL_MODEL_UNAVAILABLE";
            throw new StoreFailure("LOCAL_MODEL_UNAVAILABLE");
        }
        catch (JsonException)
        {
            transportFailure="MODEL_OUTPUT_REJECTED";
            throw new StoreFailure("MODEL_OUTPUT_REJECTED");
        }
        catch(StoreFailure error){transportFailure=error.Code;throw;}
        catch(OperationCanceledException){transportFailure="CANCELLED";throw;}
        catch(Exception){transportFailure="UNEXPECTED_TRANSPORT_FAILURE";throw;}
        finally
        {
            if(diagnostic is not null && sendStarted is long started)
            {
                // A send attempt is not proof of server execution. Report the
                // observed HTTP response separately. Diagnostic failure must
                // never replace the original transport result.
                try
                {
                    diagnostic(new LocalMafTransportObservation(model,purpose.ToString(),
                        format is null?"text":format is string?"json":"schema",
                        chat.options.temperature,chat.options.num_predict,chat.options.num_ctx,
                        chat.stream,chat.think,480,httpStatus,
                        (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                        transportFailure,completion));
                }
                catch(Exception){/* Observational only; no change to inference result. */}
            }
        }
    }

    // Missing or changed catalog evidence does not prevent source-only work.
    // It cannot be upgraded into execution authority later by observing a tag.
    private static async Task<string?> ObserveDigestAsync(string model,CancellationToken token)
    {
        try{return await new LocalOllamaModelCatalog().ObserveExactDigestAsync(model,token);}
        catch(StoreFailure){token.ThrowIfCancellationRequested();return null;}
    }

    /// <summary>
    /// Safe model-response metadata for troubleshooting local drafting.
    /// Never include content, hidden reasoning, prompts, or response payloads.
    /// </summary>
    public static string SafeCompletionSummary(string payload)
    {
        try
        {
            using var decoded = JsonDocument.Parse(payload);
            var root = decoded.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return "non-object-json-response";
            var done = root.TryGetProperty("done_reason", out var reason) &&
                reason.ValueKind == JsonValueKind.String
                ? reason.GetString() : "missing";
            var promptTokens = root.TryGetProperty("prompt_eval_count", out var prompt) &&
                prompt.ValueKind == JsonValueKind.Number &&
                prompt.TryGetInt32(out var p) ? p : 0;
            var completionTokens = root.TryGetProperty("eval_count", out var eval) &&
                eval.ValueKind == JsonValueKind.Number &&
                eval.TryGetInt32(out var e) ? e : 0;
            var chars = 0;
            var hasThinking = false;
            if (root.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.Object)
            {
                if (message.TryGetProperty("content", out var content) &&
                    content.ValueKind == JsonValueKind.String)
                    chars = content.GetString()?.Length ?? 0;
                hasThinking = message.TryGetProperty("thinking", out var thinking) &&
                    thinking.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(thinking.GetString());
            }
            return $"done_reason={done}, content_chars={chars}, " +
                $"has_thinking={hasThinking.ToString().ToLowerInvariant()}, " +
                $"prompt_tokens={promptTokens}, generated_tokens={completionTokens}";
        }
        catch (JsonException)
        {
            return "invalid-json-response";
        }
    }

    /// <summary>
    /// Pure Ollama response validator. Never turn message.thinking into a
    /// specification or persist partial generation. The completion reason is
    /// authoritative when Ollama exhausts the generation budget.
    /// </summary>
    public static string ReadAssistantContent(string payload, MafAgentPurpose purpose)
    {
        using var decoded = JsonDocument.Parse(payload);
        var response = decoded.RootElement;
        if (response.ValueKind != JsonValueKind.Object)
            throw new StoreFailure("MODEL_OUTPUT_REJECTED");

        if ((purpose is MafAgentPurpose.Specification or MafAgentPurpose.SoftwareEngineer or MafAgentPurpose.LeadSoftwareEngineer or MafAgentPurpose.QaEngineer) &&
            response.TryGetProperty("done_reason", out var reason) &&
            reason.ValueKind == JsonValueKind.String &&
            reason.GetString() == "length")
            throw new StoreFailure("MODEL_OUTPUT_TRUNCATED");

        if (!response.TryGetProperty("message", out var message) ||
            message.ValueKind != JsonValueKind.Object ||
            !message.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.String)
            throw new StoreFailure("MODEL_OUTPUT_REJECTED");

        // Ollama may send thinking without a final content field for an
        // always-thinking model. Diagnose it without logging or exposing
        // any sensitive model-generated text.
        var finalText = content.GetString() ?? "";
        var hasThinking = message.TryGetProperty("thinking", out var thinking) &&
            thinking.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(thinking.GetString());
        if (string.IsNullOrWhiteSpace(finalText))
            throw new StoreFailure(hasThinking
                ? "MODEL_THINKING_ONLY" : "MODEL_OUTPUT_REJECTED");

        // Some local Qwen templates place a complete <think>...</think> block
        // inside message.content even when think:false. Use ONLY the content
        // after a properly terminated reasoning block as the proposed answer.
        // Never save or expose anything from the thinking section.
        // Engineering answers are JSON. A real source string can itself
        // contain literal "<think>" markup; do not mistake a tag inside a
        // syntactically JSON-prefixed answer for hidden model reasoning.
        if ((purpose is MafAgentPurpose.SoftwareEngineer or MafAgentPurpose.LeadSoftwareEngineer or MafAgentPurpose.QaEngineer) &&
            finalText.TrimStart().StartsWith("{", StringComparison.Ordinal))
            return finalText.Trim();
        return purpose is MafAgentPurpose.Specification or
            MafAgentPurpose.SoftwareEngineer or MafAgentPurpose.LeadSoftwareEngineer or MafAgentPurpose.QaEngineer
            ? StripClosedThinkingPrefix(finalText) : finalText;
    }

    /// <summary>
    /// Accept the final response after a closed Qwen reasoning prefix. Some
    /// Ollama templates omit the opening tag but retain the closing tag.
    /// Open-only, nested, non-prefix or repeated tags are not safe to strip.
    /// The caller still validates the extracted product specification.
    /// </summary>
    public static string StripClosedThinkingPrefix(string text)
    {
        const string open = "<think>";
        const string close = "</think>";
        var value = text.Trim();
        var opening = value.IndexOf(open, StringComparison.OrdinalIgnoreCase);
        var closing = value.IndexOf(close, StringComparison.OrdinalIgnoreCase);
        if (opening < 0 && closing < 0)
            return value;

        // The model must finish its reasoning before the spec can be used.
        if (closing < 0 || (opening >= 0 &&
            (opening != 0 || closing <= opening + open.Length)))
            throw new StoreFailure("MODEL_THINKING_ONLY");

        // Do not attempt to interpret nested or restarted reasoning blocks.
        if (opening == 0 &&
            value[..closing].IndexOf(open, open.Length,
                StringComparison.OrdinalIgnoreCase) >= 0)
            throw new StoreFailure("MODEL_THINKING_ONLY");

        var answer = value[(closing + close.Length)..].Trim();
        if (answer.Length == 0 ||
            answer.Contains(open, StringComparison.OrdinalIgnoreCase) ||
            answer.Contains(close, StringComparison.OrdinalIgnoreCase))
            throw new StoreFailure("MODEL_THINKING_ONLY");
        return answer;
    }

    // Public for model-free contract regression checks; no credentials/tools
    // are exposed. All interview calls share the parser's JSON schema.
    public static object? ResponseFormat(MafAgentPurpose purpose) => purpose switch
    {
        MafAgentPurpose.Interview => LocalInterviewModel.InterviewOutputSchema,
        MafAgentPurpose.Architecture => "json",
        MafAgentPurpose.TechnicalLead => "json",
        MafAgentPurpose.SoftwareEngineer => "json",
        MafAgentPurpose.QaEngineer => "json",
        MafAgentPurpose.LeadSoftwareEngineer => "json",
        _ => null
    };

    // The first MAF milestone intentionally uses bounded, non-streaming turns.
    // Future streaming must retain the same loopback and output validation.
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Streaming is not enabled for planning agents.");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

internal sealed record LocalMafCompletionMetadata(string? DoneReason,long? PromptTokens,
    long? CompletionTokens,long? LoadDurationNs,long? TotalDurationNs,long? EvalDurationNs);
internal sealed record LocalMafTransportObservation(string Model,string Purpose,string Format,
    double Temperature,int NumPredict,int NumCtx,bool Stream,bool Think,int TimeoutSeconds,
    int? HttpStatus,long ElapsedMs,string? Failure,LocalMafCompletionMetadata? Completion);

public enum MafAgentPurpose
{
    Interview,
    Specification,
    Architecture,
    TechnicalLead,
    SoftwareEngineer,
    QaEngineer,
    LeadSoftwareEngineer
}

public interface IMafChatClientFactory
{
    IChatClient Create(string model, MafAgentPurpose purpose);
}

public sealed class LocalMafChatClientFactory : IMafChatClientFactory
{
    public IChatClient Create(string model, MafAgentPurpose purpose) =>
        new LocalMafChatClient(model, purpose);

    internal IChatClient CreateForQualification(string model,MafAgentPurpose purpose,
        Action<LocalMafTransportObservation> observer)
        =>new LocalMafChatClient(model,purpose){QualificationObserver=observer};
}
