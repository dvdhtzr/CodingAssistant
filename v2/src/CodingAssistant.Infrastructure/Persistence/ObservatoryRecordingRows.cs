using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed class ObservatoryPolicyRow
{
    private ObservatoryPolicyRow()
    {
    }

    internal ObservatoryPolicyRow(RecordingPolicy policy) => Apply(policy);

    public ProjectId ProjectId { get; private set; }

    public long Revision { get; private set; }

    public RecordingLevel Level { get; private set; }

    internal RecordingPolicy ToPolicy() => RecordingPolicy.Restore(ProjectId, Revision, Level);

    internal void Apply(RecordingPolicy policy)
    {
        ProjectId = policy.ProjectId;
        Revision = policy.Revision;
        Level = policy.Level;
    }
}

/// <summary>Only authenticated encrypted envelopes enter this table; no plaintext column.</summary>
internal sealed class ObservatoryCaptureRow
{
    private ObservatoryCaptureRow()
    {
    }

    internal ObservatoryCaptureRow(CaptureIdentity identity, ObservatoryEncryptedCapture envelope)
    {
        identity.Validate();
        if (envelope.Nonce.Length != ObservatoryCaptureCipher.NonceBytes ||
            envelope.Tag.Length != ObservatoryCaptureCipher.TagBytes ||
            envelope.Ciphertext.Length != identity.PlaintextBytes)
        {
            throw new ArgumentException("Invalid capture envelope.");
        }

        ProjectId = identity.ProjectId;
        Id = identity.CaptureId;
        InvocationId = identity.InvocationId;
        Round = identity.Round;
        ConsultationOrdinal = identity.ConsultationOrdinal;
        PolicyRevision = identity.PolicyRevision;
        Level = identity.Level;
        Classification = identity.Classification;
        CreatedUtc = identity.CreatedUtc;
        ExpiresUtc = identity.ExpiresUtc;
        Redacted = identity.Redacted;
        Truncated = identity.Truncated;
        PlaintextBytes = identity.PlaintextBytes;
        SchemaVersion = CaptureIdentity.SchemaVersion;
        Nonce = envelope.Nonce.ToArray();
        Ciphertext = envelope.Ciphertext.ToArray();
        Tag = envelope.Tag.ToArray();
    }

    public ProjectId ProjectId { get; private set; }

    public string Id { get; private set; } = "";

    public string InvocationId { get; private set; } = "";

    public int Round { get; private set; }

    public int? ConsultationOrdinal { get; private set; }

    public long PolicyRevision { get; private set; }

    public RecordingLevel Level { get; private set; }

    public CaptureClassification Classification { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset ExpiresUtc { get; private set; }

    public bool Redacted { get; private set; }

    public bool Truncated { get; private set; }

    public int PlaintextBytes { get; private set; }

    public int SchemaVersion { get; private set; }

    public byte[] Nonce { get; private set; } = [];

    public byte[] Ciphertext { get; private set; } = [];

    public byte[] Tag { get; private set; } = [];

    internal CaptureIdentity Identity() => new(ProjectId, Id, InvocationId, Round, ConsultationOrdinal,
        PolicyRevision, Level, Classification, CreatedUtc, ExpiresUtc, Redacted, Truncated, PlaintextBytes);

    internal ObservatoryEncryptedCapture Envelope() => new(Nonce.ToArray(), Ciphertext.ToArray(), Tag.ToArray());
}
