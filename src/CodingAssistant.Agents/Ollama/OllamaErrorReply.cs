using System.Text;
using System.Text.Json;
using CodingAssistant.Domain;

namespace CodingAssistant.Agents.Ollama;

/// <summary>The bounded error text of a refused Ollama request, and the host error code it stands for.</summary>
internal static class OllamaErrorReply
{
    internal const int MaximumTextLength = 300;
    private const int MaximumBytes = 4096;

    // Ollama ends an answer with HTTP 500 and this exact text when the model repeats one token too often.
    private const string RepeatedToken = "prediction aborted, token repeat limit reached";

    // Ollama refuses to load a model it cannot fit, and says so in its own words. The owner can act on
    // this one: free memory, or unload another model. Matched on the fragment, because the message
    // carries the sizes it measured.
    private static readonly string[] CouldNotLoad =
    [
        "requires more system memory",
        "unable to load model",
        "llama runner process has terminated",
        "error loading model",
        // The model process ended before it could answer, seen when little memory was free.
        "llama-server process no longer running",
        "CUDA error: shared object initialization failed",
    ];

    /// <summary>
    /// A request that was started but aborted may be asked again. A model that could not be loaded is
    /// reported separately, because the owner can free memory and try again. Anything else means the
    /// model is unavailable.
    /// </summary>
    internal static ErrorCode Code(string? text) =>
        text == RepeatedToken ? ErrorCode.ModelOutputAborted
        : text is not null && CouldNotLoad.Any(fragment => text.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            ? ErrorCode.LocalModelNotLoaded
        : ErrorCode.LocalModelUnavailable;

    /// <summary>Reads only the documented "error" field, on one line. Null when there is none.</summary>
    internal static async Task<string?> ReadAsync(HttpContent content, CancellationToken cancellation)
    {
        try
        {
            await using var stream = await content.ReadAsStreamAsync(cancellation);
            var buffer = new byte[MaximumBytes];
            var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellation);
            using var body = JsonDocument.Parse(buffer.AsMemory(0, length));
            if (body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty("error", out var error) ||
                error.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var text = new StringBuilder();
            foreach (var character in error.GetString()!.Take(MaximumTextLength))
            {
                text.Append(char.IsControl(character) ? ' ' : character);
            }

            return text.ToString().Trim();
        }
        catch (Exception unreadable) when (unreadable is JsonException or IOException or HttpRequestException or InvalidOperationException)
        {
            return null; // The status alone still decides the outcome.
        }
    }
}
