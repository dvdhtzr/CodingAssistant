using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Observatory;

/// <summary>Optional historical artifact evidence. Nullable model/response hashes are honest
/// absence of digest pinning on an ordinary lease, never inferred provider identity.</summary>
public sealed record ObservatoryArtifactReceipt(string ProjectId, string InvocationId, int Round, int Attempt,
    string LeaseId, string Operation, string Role, string Model, string ReferenceSha256, string? SourceSha256,
    string? ModelDigest, string? ResponseSha256, long EvidenceSequence, string ArtifactType, string ArtifactId,
    long? ArtifactSequence, string ArtifactSha256, string Status, IReadOnlyList<ObservatoryArtifactHandoff> Handoffs);

public sealed record ObservatoryArtifactHandoff(long Sequence, string Kind, string Actor, string Recipient);

public interface IObservatoryArtifactReader
{
    Task<ObservatoryArtifactReceipt?> ReadAsync(ProjectId project, string invocationId, string leaseId,
        CancellationToken cancellation);
}
