using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Application.Engineering;

/// <summary>New-mode current authority. The durable implementation checks the job, run, plan, source,
/// task and exact native provider receipt; no model input can confer any of these permissions.</summary>
public interface INativeEngineerAuthority
{
    Task RequireCurrentAsync(NativeEngineerScope scope, CancellationToken cancellation);

    /// <summary>Atomically burn one exact dispatch receipt and return only the authorized persisted source.</summary>
    Task<IReadOnlyList<EngineeringSourceFile>> AdmitAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn,
        CancellationToken cancellation);

    /// <summary>Revalidate authority and persist the exact completed receipt before continuation.</summary>
    Task CompleteAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn, AtlasInspection inspection,
        CancellationToken cancellation);

    Task RequireCoordinatedAsync(NativeEngineerScope scope, CoordinationSourceRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task<IReadOnlyList<EngineeringSourceFile>> AdmitCoordinatedAtlasAsync(NativeEngineerScope scope,
        NativeAtlasTurn turn, CoordinationSourceRound round, IReadOnlyList<CoordinationModel> pins,
        CancellationToken cancellation) => throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task CompleteCoordinatedAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn, AtlasInspection inspection,
        CoordinationSourceRound round, IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);
}

/// <summary>Typed entry to the existing bounded read-only gateway. Not a callable MAF function.</summary>
public interface INativeAtlasInspector
{
    AtlasInspectionReply Inspect(string operation, string argument, string planSha256,
        IReadOnlyList<EngineeringSourceFile> files, CancellationToken cancellation);
}

/// <summary>Source save for a qualified mode: exact validated candidate and current authority in the save transaction.</summary>
public interface IQualifiedEngineerCommit
{
    Task CommitAsync(EngineeringResult result, IAtlasLedger ledger, DateTimeOffset now, CancellationToken cancellation);
}
