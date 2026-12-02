using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>Minimal permanent attempt exclusion, independent of project deletion.
/// A reservation is not a possible-launch claim. The conservative possible-launch marker
/// adds a cleanup fence, never execution authority or a cleanup confirmation.</summary>
public sealed class NativePilotAttempt
{
    private NativePilotAttempt()
    {
        AttemptId = "";
    }

    private NativePilotAttempt(string attemptId, bool historical)
    {
        AttemptId = HexId.Require(attemptId);
        Historical = historical;
    }

    public string AttemptId { get; private set; }
    public bool Historical { get; private set; }
    public bool CleanupPending { get; private set; }

    public static NativePilotAttempt Reserve(string attemptId) => new(attemptId, false);

    public static NativePilotAttempt ExcludeHistorical(string attemptId) => new(attemptId, true);

    public void MarkPossibleLaunch(NativeDispatchObligation obligation)
    {
        obligation.RequireIntact();
        if (Historical || CleanupPending || obligation.AttemptId != AttemptId ||
            obligation.State != NativeDispatchObligationState.PossibleLaunch)
        {
            throw new DomainException(ErrorCode.PilotNativeRecoveryIdentityInvalid);
        }

        CleanupPending = true;
    }
}
