using System.Text.Json;
using CodingAssistant.Application.Execution;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Trusted host inspector/transport seam. The digest binds owner-local receipt and file pins;
/// the summary and transport are read-only metadata, not evidence of executable qualification.
/// No production implementation is registered.</summary>
public sealed record NativePilotEvidence(string HistoricalBindingSha256, JsonElement HistoricalSummary, string TransportJson,
    NativeTransportSnapshot Snapshot);

public interface INativePilotEvidenceReader
{
    Task<NativePilotEvidence?> ReadAsync(AppDbContext context, string proposalId, string attemptId,
        CancellationToken cancellation);
}
