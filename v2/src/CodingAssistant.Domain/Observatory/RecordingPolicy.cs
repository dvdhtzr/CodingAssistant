using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Observatory;

public enum RecordingLevel
{
    Operational,
    Detailed,
    FullProtocol,
}

public enum CaptureClassification
{
    Instructions,
    Context,
    Response,
    AtlasArguments,
    AtlasResult,
    ProviderRequest,
    ProviderResponse,
}

/// <summary>Approved G1 limits. Existing authoritative activity is not subject to diagnostic eviction.</summary>
public static class CaptureLimits
{
    public const int MaxCaptureBytes = 2 * 1024 * 1024;
    public const long MetadataBytesPerProject = 256L * 1024 * 1024;
    public const long ContentBytesPerProject = 512L * 1024 * 1024;
    public const long GlobalDiagnosticBytes = 2L * 1024 * 1024 * 1024;
    public const int MetadataDays = 30;
    public const int ContentDays = 7;

    public static bool Allows(RecordingLevel level, CaptureClassification classification) =>
        (level is RecordingLevel.Detailed or RecordingLevel.FullProtocol) &&
        (classification switch
        {
            CaptureClassification.Instructions or CaptureClassification.Context or CaptureClassification.Response or
                CaptureClassification.AtlasArguments or CaptureClassification.AtlasResult => true,
            CaptureClassification.ProviderRequest or CaptureClassification.ProviderResponse => level == RecordingLevel.FullProtocol,
            _ => false,
        });
}

/// <summary>Pure consent rules; callers must load and update the current policy atomically.</summary>
public sealed record RecordingPolicy
{
    private RecordingPolicy(ProjectId projectId, long revision, RecordingLevel level)
    {
        ProjectId = projectId;
        Revision = revision;
        Level = level;
    }

    public ProjectId ProjectId { get; }

    public long Revision { get; }

    public RecordingLevel Level { get; }

    public static RecordingPolicy Default(ProjectId projectId) =>
        new(ProjectId.Parse(projectId.Value), 0, RecordingLevel.Operational);

    public static RecordingPolicy Restore(ProjectId projectId, long revision, RecordingLevel level)
    {
        if (revision < 0 || !Enum.IsDefined(level) || (revision == 0 && level != RecordingLevel.Operational))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new RecordingPolicy(ProjectId.Parse(projectId.Value), revision, level);
    }

    public string ConfirmationFor(RecordingLevel level) =>
        FormattableString.Invariant($"RECORD {ProjectId.Value} {Revision} {level}");

    public RecordingPolicy Change(long expectedRevision, RecordingLevel level, string? confirmation, bool qualified)
    {
        if (expectedRevision != Revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (!Enum.IsDefined(level) || Revision == long.MaxValue)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (level != RecordingLevel.Operational && !qualified)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (!string.Equals(confirmation, ConfirmationFor(level), StringComparison.Ordinal))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        // Every explicit change invalidates all older consent snapshots, even same-level renewal.
        return new RecordingPolicy(ProjectId, Revision + 1, level);
    }

    public bool Allows(ProjectId projectId, long revision, CaptureClassification classification, bool qualified) =>
        qualified && ProjectId == projectId && Revision == revision && CaptureLimits.Allows(Level, classification);
}
