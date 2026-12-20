using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>Deterministic fault points for the model-free M1 lifecycle qualification seam.</summary>
public enum M1QualificationFaultPoint
{
    None,
    BeforeStartCheckpoint,
    AfterStartCheckpoint,
    BeforeEvidenceWrite,
    AfterEvidenceWriteBeforeTerminalCommit,
    CleanupUncertain,
}

public enum M1QualificationState
{
    Authorized,
    Starting,
    Running,
    Cancelling,
    Succeeded,
    Failed,
    Cancelled,
    RecoveryBlocked,
}

/// <summary>Exact control-plane bindings required on every lifecycle operation.</summary>
public sealed record M1QualificationBinding(
    string TaskId,
    string RunId,
    string PlanHash,
    string SourceHash,
    string EvaluatorHash);

/// <summary>
/// Durable-style qualification snapshot. The production host does not register this seam;
/// callers supply the journal so crash windows can be exercised without an external worker.
/// </summary>
public sealed record M1QualificationSnapshot(
    M1QualificationBinding Binding,
    M1QualificationState State,
    int DispatchCount,
    string? EvidenceSha256,
    bool TerminalCommitted);

public interface IM1QualificationJournal
{
    Task<M1QualificationSnapshot?> ReadAsync(string runId, CancellationToken cancellation);

    Task WriteAsync(M1QualificationSnapshot snapshot, CancellationToken cancellation);
}

/// <summary>In-memory journal intended only for deterministic tests and fault injection.</summary>
public sealed class InMemoryM1QualificationJournal : IM1QualificationJournal
{
    private readonly Dictionary<string, M1QualificationSnapshot> snapshots = new(StringComparer.Ordinal);

    public Task<M1QualificationSnapshot?> ReadAsync(string runId, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lock (snapshots)
        {
            return Task.FromResult(snapshots.GetValueOrDefault(runId));
        }
    }

    public Task WriteAsync(M1QualificationSnapshot snapshot, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        lock (snapshots)
        {
            snapshots[snapshot.Binding.RunId] = snapshot;
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Model-free lifecycle qualification behind the closed M1 execution boundary.
/// It never starts a process and is not registered by the host composition root.
/// </summary>
public sealed class M1QualificationLifecycle(IM1QualificationJournal journal)
{
    public async Task<M1QualificationSnapshot> InitializeAsync(
        M1QualificationBinding binding,
        CancellationToken cancellation = default)
    {
        if (!HexId.IsValid(binding.TaskId) || !HexId.IsValid(binding.RunId) ||
            !Sha256Hex.IsValid(binding.PlanHash) || !Sha256Hex.IsValid(binding.SourceHash) ||
            !Sha256Hex.IsValid(binding.EvaluatorHash))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var existing = await journal.ReadAsync(binding.RunId, cancellation);
        if (existing is not null)
        {
            if (existing.Binding != binding)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            return existing;
        }

        var initial = new M1QualificationSnapshot(binding, M1QualificationState.Authorized, 0, null, false);
        await journal.WriteAsync(initial, cancellation);
        return initial;
    }

    public async Task<M1QualificationSnapshot> StartAsync(
        M1QualificationBinding binding,
        M1QualificationFaultPoint fault = M1QualificationFaultPoint.None,
        CancellationToken cancellation = default)
    {
        var current = await RequireAsync(binding, cancellation);
        if (current.State is M1QualificationState.RecoveryBlocked or M1QualificationState.Cancelled or
            M1QualificationState.Succeeded or M1QualificationState.Failed)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (current.DispatchCount != 0)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (fault == M1QualificationFaultPoint.BeforeStartCheckpoint)
        {
            throw new M1QualificationFaultException(fault);
        }

        var starting = current with
        {
            State = M1QualificationState.Starting,
            DispatchCount = 1,
        };
        await journal.WriteAsync(starting, cancellation);
        ThrowIf(fault, M1QualificationFaultPoint.AfterStartCheckpoint);

        var running = starting with { State = M1QualificationState.Running };
        await journal.WriteAsync(running, cancellation);
        return running;
    }

    public async Task<M1QualificationSnapshot> CompleteAsync(
        M1QualificationBinding binding,
        ReadOnlyMemory<byte> evidence,
        M1QualificationFaultPoint fault = M1QualificationFaultPoint.None,
        CancellationToken cancellation = default)
    {
        var current = await RequireAsync(binding, cancellation);
        if (current.State is not (M1QualificationState.Running or M1QualificationState.Succeeded))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var digest = Sha256Hex.Of(evidence.Span).Value;
        if (current.EvidenceSha256 is not null && current.EvidenceSha256 != digest)
        {
            throw new DomainException(ErrorCode.ExecutionPlanConflict);
        }

        if (current.TerminalCommitted)
        {
            return current;
        }

        ThrowIf(fault, M1QualificationFaultPoint.BeforeEvidenceWrite);
        var evidenceSaved = current with { EvidenceSha256 = digest };
        await journal.WriteAsync(evidenceSaved, cancellation);
        ThrowIf(fault, M1QualificationFaultPoint.AfterEvidenceWriteBeforeTerminalCommit);

        var terminal = evidenceSaved with
        {
            State = M1QualificationState.Succeeded,
            TerminalCommitted = true,
        };
        await journal.WriteAsync(terminal, cancellation);
        return terminal;
    }

    public async Task<M1QualificationSnapshot> CancelAsync(
        M1QualificationBinding binding,
        M1QualificationFaultPoint fault = M1QualificationFaultPoint.None,
        CancellationToken cancellation = default)
    {
        var current = await RequireAsync(binding, cancellation);
        if (current.State == M1QualificationState.Cancelled)
        {
            return current;
        }

        if (current.State == M1QualificationState.Authorized)
        {
            var cancelled = current with { State = M1QualificationState.Cancelled };
            await journal.WriteAsync(cancelled, cancellation);
            return cancelled;
        }

        if (current.State is not (M1QualificationState.Starting or M1QualificationState.Running or
            M1QualificationState.Cancelling))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var cancelling = current with { State = M1QualificationState.Cancelling };
        await journal.WriteAsync(cancelling, cancellation);
        if (fault == M1QualificationFaultPoint.CleanupUncertain)
        {
            var blocked = cancelling with { State = M1QualificationState.RecoveryBlocked };
            await journal.WriteAsync(blocked, cancellation);
            throw new M1QualificationFaultException(fault);
        }

        var result = cancelling with { State = M1QualificationState.Cancelled };
        await journal.WriteAsync(result, cancellation);
        return result;
    }

    /// <summary>Fences active work. It never resumes, retries, or certifies cleanup.</summary>
    public async Task<M1QualificationSnapshot> RecoverAsync(
        M1QualificationBinding binding,
        CancellationToken cancellation = default)
    {
        var current = await RequireAsync(binding, cancellation);
        if (current.State is M1QualificationState.Starting or M1QualificationState.Running or
            M1QualificationState.Cancelling)
        {
            var blocked = current with { State = M1QualificationState.RecoveryBlocked };
            await journal.WriteAsync(blocked, cancellation);
            return blocked;
        }

        return current;
    }

    public Task<M1QualificationSnapshot> ReadAsync(M1QualificationBinding binding, CancellationToken cancellation = default) =>
        RequireAsync(binding, cancellation);

    private async Task<M1QualificationSnapshot> RequireAsync(M1QualificationBinding binding,
        CancellationToken cancellation)
    {
        if (!HexId.IsValid(binding.TaskId) || !HexId.IsValid(binding.RunId) ||
            !Sha256Hex.IsValid(binding.PlanHash) || !Sha256Hex.IsValid(binding.SourceHash) ||
            !Sha256Hex.IsValid(binding.EvaluatorHash))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var current = await journal.ReadAsync(binding.RunId, cancellation) ??
            throw new DomainException(ErrorCode.NotFound);
        if (current.Binding != binding)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return current;
    }

    private static void ThrowIf(M1QualificationFaultPoint actual, M1QualificationFaultPoint expected)
    {
        if (actual == expected)
        {
            throw new M1QualificationFaultException(actual);
        }
    }
}

public sealed class M1QualificationFaultException(M1QualificationFaultPoint point) : Exception(
    $"Deterministic M1 qualification fault injected at {point}.")
{
    public M1QualificationFaultPoint Point { get; } = point;
}
