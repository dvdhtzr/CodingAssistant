using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Engineering;

/// <summary>Current planning, source and lineage observed together in one read transaction.</summary>
public sealed record VerificationSource(EngineeringRunState State, bool LatestSource, string? LineageSha256)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SourceDiagnosticCurrent { get; init; }
}

public interface IEngineeringVerificationReader
{
    Task<VerificationSource> ReadAsync(ProjectId projectId, string runId, CancellationToken cancellation);
}
