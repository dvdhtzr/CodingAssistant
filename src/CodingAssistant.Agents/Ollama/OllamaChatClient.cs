using System.Net;
using System.Text;
using System.Text.Json;
using CodingAssistant.Agents.ProductOwner;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Inference;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Agents.Ollama;

/// <summary>Creates the chat client used for one agent call.</summary>
public interface IChatClientFactory
{
    IChatClient Create(string model, AgentPurpose purpose);
}

internal sealed class OllamaChatClientFactory(ILoggerFactory loggers, Func<HttpMessageHandler>? handlers = null,
    OllamaTransportOptions? options = null) : IChatClientFactory
{
    public IChatClient Create(string model, AgentPurpose purpose) =>
        new OllamaChatClient(model, purpose, loggers.CreateLogger<OllamaChatClient>(), handlers?.Invoke(),
            options?.RequestTimeout);
}

/// <summary>
/// A small, non-streaming <see cref="IChatClient"/> for Microsoft Agent Framework agents (ported from
/// v1 <c>LocalMafChatClient</c>). The only transport is IPv4 loopback Ollama: no proxy, redirects,
/// cookies, tools or cloud fallback. Capacity, leases and activity are handled by the inference gate,
/// not here.
/// </summary>
public sealed partial class OllamaChatClient(string model, AgentPurpose purpose, ILogger<OllamaChatClient> logger,
    HttpMessageHandler? handler = null, TimeSpan? requestTimeout = null) : IChatClient
{
    public static readonly Uri Endpoint = new("http://127.0.0.1:11434/");
    private const int MaxMessages = 35;
    private const int MaxMessageChars = 18_000;
    private const int MaxTotalChars = 58_000;
    private const int MaxResponseBytes = 130_000;

    // Configured only on the per-call client by AgentInvoker for opted-in initial SE traces.
    internal Func<OllamaRoundMetadata, Task>? ObserveRound { get; set; }

    internal Func<string, string, string?, Task>? ObserveProtectedRound { get; set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ModelName.Require(model);
        if (options?.Tools is { Count: > 0 })
        {
            throw new DomainException(ErrorCode.InvalidInput); // Agents have no tools.
        }

        var conversation = Conversation(messages, options);
        var body = JsonSerializer.Serialize(BuildRequest(conversation));
        using var client = new HttpClient(handler ?? new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
        }, disposeHandler: handler is null)
        {
            BaseAddress = Endpoint,
            Timeout = requestTimeout ?? OllamaTransportOptions.DefaultRequestTimeout,
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("api/chat", UriKind.Relative))
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

        string? payload = null;
        string? acceptedAnswer = null;
        int? httpStatus = null;
        var outcome = "RequestFailed";
        try
        {
            try
            {
                using var response = await client.SendAsync(request, cancellationToken);
                httpStatus = (int)response.StatusCode;
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    outcome = "HttpError";
                    throw new DomainException(ErrorCode.ModelNotInstalled);
                }

                if (!response.IsSuccessStatusCode)
                {
                    outcome = "HttpError";
                    var reason = await OllamaErrorReply.ReadAsync(response.Content, cancellationToken);
                    var code = OllamaErrorReply.Code(reason);
                    LogHttpError(purpose, (int)response.StatusCode, reason ?? "no error text", code.Code);
                    throw new DomainException(code);
                }

                payload = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new DomainException(ErrorCode.LocalModelUnavailable, exception);
            }

            outcome = "AnswerRejected";
            try
            {
                if (purpose is AgentPurpose.McpFixtureSelection or AgentPurpose.McpFixtureContinuation)
                {
                    using var wire = JsonDocument.Parse(payload);
                    var root = wire.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("model", out var returnedModel) ||
                        returnedModel.ValueKind != JsonValueKind.String || returnedModel.GetString() != model)
                    {
                        throw new DomainException(ErrorCode.ModelOutputRejected);
                    }
                }

                var answer = OllamaResponse.ReadAssistantContent(payload, purpose);
                outcome = "AnswerReturned";
                acceptedAnswer = answer;
                return new ChatResponse(new ChatMessage(ChatRole.Assistant, answer));
            }
            catch (JsonException)
            {
                LogRejected(purpose, "invalid-json-response", ErrorCode.ModelOutputRejected.Code);
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }
            catch (DomainException rejected)
            {
                // Metadata only: no prompt, answer, thinking or payload is logged.
                LogRejected(purpose, OllamaResponse.SafeCompletionSummary(payload), rejected.Error.Code);
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            outcome = "Cancelled";
            throw;
        }
        finally
        {
            if (ObserveRound is { } observe)
            {
                try
                {
                    // Exact prepared HTTP message array, including Agent Framework's system instructions.
                    // For request failures delivery is unknown; never claim provider receipt.
                    await observe(new OllamaRoundMetadata(
                        conversation.Select(m => new OllamaMessageMetadata(m.Role, m.Content.Length)).ToArray(),
                        Encoding.UTF8.GetByteCount(body), outcome, httpStatus, OllamaCompletionMetadata.Read(payload)));
                }
                catch (Exception)
                {
                    // Observation cannot replace the transport result or exception.
                }
            }

            // The actual serialized request and received body are used only by the
            // separately admitted protected callback. No extra raw buffer or log.
            if (ObserveProtectedRound is { } capture && payload is not null &&
                outcome is ("AnswerReturned" or "AnswerRejected"))
            {
                try
                {
                    ObserveProtectedRound = null; // One shot for this admitted lease.
                    await capture(body, payload, acceptedAnswer);
                }
                catch (Exception)
                {
                    // Optional capture must never replace inference or validation.
                }
            }
        }
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Streaming is not enabled for agents.");

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    /// <summary>Response format per purpose: the interview has a JSON schema; specifications are Markdown.</summary>
    internal static object? ResponseFormat(AgentPurpose purpose) => purpose switch
    {
        AgentPurpose.Interview => ProductOwnerContracts.InterviewOutputSchema,
        AgentPurpose.BehavioralContractReview => BehavioralVerdictSchema,
        AgentPurpose.LeadSoftwareEngineer => LeadFileSchema,
        AgentPurpose.QaEngineer => QaFileSchema,
        AgentPurpose.CausalEvidenceSelection => CausalSelectionContract.ResponseSchema,
        AgentPurpose.McpFixtureSelection => McpSelectionSchema,
        AgentPurpose.McpFixtureContinuation => McpContinuationSchema,
        AgentPurpose.Specification or AgentPurpose.DraftFile or AgentPurpose.HtmlPreview => null,
        _ => "json",
    };

    // Provider-side shape guidance only; QaReviewContract still validates every response
    // against the exact approved criteria and source. The provider cannot grant acceptance.
    private static readonly object QaFileSchema = new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "summary", "findings", "manualChecks", "implementationEvidence", "crossFileObservations" },
        properties = new
        {
            summary = QaText(16, 1600),
            findings = QaArray(0, 6, new
            {
                type = "object",
                additionalProperties = false,
                required = new[] { "severity", "requirement", "evidence", "recommendation", "criterionId", "sourceExcerpt" },
                properties = new
                {
                    severity = new { type = "string", @enum = new[] { "Critical", "Major", "Minor" } },
                    requirement = QaText(8, 260),
                    evidence = QaText(12, 500),
                    recommendation = QaText(12, 500),
                    criterionId = new { anyOf = new object[] { new { type = "string" }, new { type = "null" } } },
                    sourceExcerpt = new { anyOf = new object[] { QaText(8, 240), new { type = "null" } } },
                },
            }),
            manualChecks = QaArray(1, 6, QaText(12, 350)),
            implementationEvidence = QaArray(0, 4, new
            {
                type = "object",
                additionalProperties = false,
                required = new[] { "criterionId", "sourceExcerpt", "explanation" },
                properties = new
                {
                    criterionId = new { type = "string" },
                    sourceExcerpt = QaText(8, 240),
                    explanation = QaText(12, 240),
                },
            }),
            crossFileObservations = QaArray(0, 3, new
            {
                type = "object",
                additionalProperties = false,
                required = new[] { "criterionId", "causePath", "causeExcerpt", "explanation" },
                properties = new
                {
                    criterionId = new { type = "string" },
                    causePath = new { type = "string" },
                    causeExcerpt = QaText(8, 240),
                    explanation = QaText(12, 240),
                },
            }),
        },
    };

    private static object QaText(int minimum, int maximum) =>
        new { type = "string", minLength = minimum, maxLength = maximum };

    private static object QaArray(int minimum, int maximum, object items) =>
        new { type = "array", minItems = minimum, maxItems = maximum, items };

    private static readonly object McpSelectionSchema = new
    {
        type = "object",
        properties = new
        {
            tool = new { type = "string", @enum = new[] { Domain.Capabilities.McpFixtureProtocol.ToolName } },
            factId = new { type = "string", @enum = new[] { "storage", "journal" } },
        },
        required = new[] { "tool", "factId" },
        additionalProperties = false,
    };

    private static readonly object McpContinuationSchema = new
    {
        type = "object",
        properties = new { fact = new { type = "string" } },
        required = new[] { "fact" },
        additionalProperties = false,
    };

    private static readonly object BehavioralVerdictSchema = new
    {
        type = "object",
        properties = new
        {
            verdict = new { type = "string", @enum = new[] { "Addressed", "NotAddressed", "UnableToDetermine" } },
            rationale = new { type = "string", minLength = 12, maxLength = 500 },
        },
        required = new[] { "verdict", "rationale" },
        additionalProperties = false,
    };

    private static List<(string Role, string Content)> Conversation(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        var history = messages.ToArray();
        if (history.Length is < 1 or > MaxMessages ||
            history.Any(m => m.Role.Value is not ("system" or "user" or "assistant")))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var conversation = history.Select(m => (Role: m.Role.Value, Content: m.Text ?? "")).ToList();

        // Agent Framework passes agent instructions in the options rather than as a system message.
        if (!string.IsNullOrWhiteSpace(options?.Instructions) &&
            !conversation.Any(m => m.Role == "system" && m.Content == options.Instructions))
        {
            conversation.Insert(0, ("system", options.Instructions));
        }

        if (!conversation.Any(m => m.Role == "system") || conversation.Any(m => m.Content.Length > MaxMessageChars) ||
            conversation.Sum(m => m.Content.Length) > MaxTotalChars)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return conversation;
    }

    private object BuildRequest(List<(string Role, string Content)> conversation) => new
    {
        model,
        stream = false,
        think = false,
        format = ResponseFormat(purpose),
        messages = conversation.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
        options = new
        {
            temperature = purpose switch
            {
                AgentPurpose.Architecture or AgentPurpose.DraftPlan or AgentPurpose.DraftFile => 0.15,
                AgentPurpose.HtmlPreview => 0.1,
                AgentPurpose.BehavioralContractReview or AgentPurpose.CausalEvidenceSelection or
                    AgentPurpose.McpFixtureSelection or AgentPurpose.McpFixtureContinuation => 0.0,
                _ => 0.2,
            },
            num_predict = purpose switch
            {
                AgentPurpose.Interview => 750,
                AgentPurpose.Specification => 4800,
                AgentPurpose.TechnicalLead => 3500,
                AgentPurpose.SoftwareEngineer => 8000,
                AgentPurpose.QaEngineer => 2200,
                AgentPurpose.BehavioralContractReview => 768,
                AgentPurpose.CausalEvidenceSelection => 12288,
                AgentPurpose.McpFixtureSelection => 256,
                AgentPurpose.McpFixtureContinuation => 2048,
                AgentPurpose.LeadSoftwareEngineer => 3500,
                AgentPurpose.DraftPlan => 1000,
                AgentPurpose.DraftFile => 3000,
                AgentPurpose.HtmlPreview => 650,
                _ => 1800,
            },
            num_ctx = purpose switch
            {
                AgentPurpose.SoftwareEngineer or AgentPurpose.LeadSoftwareEngineer => 16384,
                AgentPurpose.CausalEvidenceSelection => 32768,
                AgentPurpose.Specification => 12288,
                AgentPurpose.HtmlPreview => 2048,
                _ => 8192,
            },
        },
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ollama {Purpose} output rejected: {Summary} result={Code}")]
    private partial void LogRejected(AgentPurpose purpose, string summary, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ollama {Purpose} request failed: HTTP {Status}: {Reason} result={Code}")]
    private partial void LogHttpError(AgentPurpose purpose, int status, string reason, string code);
}
