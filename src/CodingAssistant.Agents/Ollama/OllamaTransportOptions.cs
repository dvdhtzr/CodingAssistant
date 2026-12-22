namespace CodingAssistant.Agents.Ollama;

/// <summary>How long one local model request may take, including the time Ollama needs to load the model.</summary>
public sealed record OllamaTransportOptions
{
    /// <summary>Large local models can take many minutes to load before they produce any output.</summary>
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromMinutes(30);

    public TimeSpan RequestTimeout { get; init; } = DefaultRequestTimeout;

    /// <summary>
    /// Limit for one whole qualified engineer invocation of up to five rounds. It scales with the request
    /// limit so that a single slow model load cannot use up the invocation.
    /// </summary>
    internal TimeSpan EngineerInvocationTimeout => RequestTimeout * 2.5;
}
