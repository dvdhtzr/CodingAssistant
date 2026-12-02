namespace CodingAssistant.Domain.Execution;

/// <summary>Durable, bounded run-state receipt; never a worker message or proof of execution.</summary>
public sealed class M1RunEvent
{
    private M1RunEvent()
    {
        RunId = Kind = "";
    }

    public string RunId { get; private set; }

    public long Sequence { get; private set; }

    public string Kind { get; private set; }

    public M1RunState State { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public static M1RunEvent Create(M1RunIntent run, long sequence, string kind, DateTimeOffset now)
    {
        if (sequence < 1 || (kind, run.State) is not
            (("IntentCreated", M1RunState.AwaitingExecutionAuthorization) or
            ("ExecutionPlanPrepared", M1RunState.Previewed) or
            ("ExecutionAuthorized", M1RunState.Authorized) or
            ("IntentCancelled", M1RunState.Cancelled) or
            ("ExecutionCancelled", M1RunState.Cancelled) or
            ("ExecutionRecoveryBlocked", M1RunState.RecoveryBlocked)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new M1RunEvent { RunId = run.Id, Sequence = sequence, Kind = kind, State = run.State, CreatedUtc = now };
    }
}
