namespace CodingAssistant.Application.Observatory;

/// <summary>Transient, adapter-owned completed round. Selected fields, not a reconstructed HTTP body.
/// Never persist or log this object; only its separately sanitized projections are eligible.</summary>
public sealed record QualifiedNativeCall(string Name, string ArgumentName, string Argument, int? ProviderIndex);

public sealed record QualifiedRoundContent(string RequestBody, bool Streaming, int WireBytes, int Frames,
    int AnswerCharacters, string? Answer, QualifiedNativeCall? Call, int? PromptEvalCount, int? EvalCount,
    long? TotalDuration, long? LoadDuration, long? PromptEvalDuration, long? EvalDuration);
