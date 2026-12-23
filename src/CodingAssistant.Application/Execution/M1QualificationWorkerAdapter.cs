using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

/// <summary>Closed native boundary used only by the qualification adapter.</summary>
public interface IM1QualificationWorkerBoundary
{
    Task<M1QualificationWorkerResult> DispatchAsync(M1QualificationWorkerRequest request,
        CancellationToken cancellation);
}

public sealed record M1QualificationWorkerRequest(
    M1QualificationBinding Binding,
    string WorkerExecutableSha256,
    string WorkerModuleClosureSha256,
    string EvaluatorExecutableSha256,
    string EvaluatorModuleClosureSha256,
    ReadOnlyMemory<byte> Payload);

public sealed record M1QualificationWorkerResult(ReadOnlyMemory<byte> Evidence, bool CleanupConfirmed);

/// <summary>
/// Bridges the durable lifecycle to a fixed native worker boundary. This class is deliberately
/// not registered by the production host; it is a qualification seam only.
/// </summary>
public sealed class M1QualificationWorkerAdapter(
    M1QualificationLifecycle lifecycle,
    IM1QualificationWorkerBoundary boundary)
{
    private readonly SemaphoreSlim dispatchGate = new(1, 1);

    public async Task<M1QualificationSnapshot> DispatchAsync(
        M1QualificationBinding binding,
        string workerExecutableSha256,
        string workerModuleClosureSha256,
        string evaluatorExecutableSha256,
        string evaluatorModuleClosureSha256,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellation = default)
    {
        await dispatchGate.WaitAsync(cancellation);
        try
        {
            return await DispatchCoreAsync(binding, workerExecutableSha256, workerModuleClosureSha256,
                evaluatorExecutableSha256, evaluatorModuleClosureSha256, payload, cancellation);
        }
        finally
        {
            dispatchGate.Release();
        }
    }

    private async Task<M1QualificationSnapshot> DispatchCoreAsync(
        M1QualificationBinding binding,
        string workerExecutableSha256,
        string workerModuleClosureSha256,
        string evaluatorExecutableSha256,
        string evaluatorModuleClosureSha256,
        ReadOnlyMemory<byte> payload,
        CancellationToken cancellation)
    {
        RequireSha256(workerExecutableSha256);
        RequireSha256(workerModuleClosureSha256);
        RequireSha256(evaluatorExecutableSha256);
        RequireSha256(evaluatorModuleClosureSha256);
        if (payload.IsEmpty)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var existing = await lifecycle.ReadAsync(binding, cancellation);
        if (existing.TerminalCommitted)
        {
            return existing;
        }

        await lifecycle.StartAsync(binding, cancellation: cancellation);
        try
        {
            var result = await boundary.DispatchAsync(new M1QualificationWorkerRequest(binding,
                workerExecutableSha256, workerModuleClosureSha256, evaluatorExecutableSha256,
                evaluatorModuleClosureSha256, payload), cancellation);
            if (result.Evidence.IsEmpty || !result.CleanupConfirmed)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            return await lifecycle.CompleteAsync(binding, result.Evidence, cancellation: cancellation);
        }
        catch
        {
            // The worker may have started, so nothing here proves it is gone. Block the run for
            // recovery instead of recording it as cancelled. A finished run is left unchanged.
            await lifecycle.RecoverAsync(binding, CancellationToken.None);
            throw;
        }
    }

    private static void RequireSha256(string value)
    {
        if (!Sha256Hex.IsValid(value))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }
}
