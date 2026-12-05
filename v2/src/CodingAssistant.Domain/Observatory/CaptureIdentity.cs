using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Observatory;

/// <summary>Authenticated metadata for one sanitized capture, not a proof that capture was authorized.</summary>
public sealed record CaptureIdentity(
    ProjectId ProjectId,
    string CaptureId,
    string InvocationId,
    int Round,
    int? ConsultationOrdinal,
    long PolicyRevision,
    RecordingLevel Level,
    CaptureClassification Classification,
    DateTimeOffset CreatedUtc,
    DateTimeOffset ExpiresUtc,
    bool Redacted,
    bool Truncated,
    int PlaintextBytes)
{
    public const int SchemaVersion = 1;

    public void Validate()
    {
        var tool = Classification is CaptureClassification.AtlasArguments or CaptureClassification.AtlasResult;
        if (!HexId.IsValid(ProjectId.Value) || !HexId.IsValid(CaptureId) || !HexId.IsValid(InvocationId) ||
            Round is < 1 or > 5 || PolicyRevision <= 0 || !CaptureLimits.Allows(Level, Classification) ||
            (tool ? ConsultationOrdinal is not (1 or 2) : ConsultationOrdinal is not null) ||
            CreatedUtc.Offset != TimeSpan.Zero || ExpiresUtc.Offset != TimeSpan.Zero ||
            ExpiresUtc <= CreatedUtc || ExpiresUtc - CreatedUtc > TimeSpan.FromDays(CaptureLimits.ContentDays) ||
            PlaintextBytes is < 1 or > CaptureLimits.MaxCaptureBytes)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    public bool IsCurrent(RecordingPolicy policy, DateTimeOffset now, bool qualified)
    {
        Validate();
        return policy.Level == Level && policy.Allows(ProjectId, PolicyRevision, Classification, qualified) &&
            now >= CreatedUtc && now < ExpiresUtc;
    }
}
