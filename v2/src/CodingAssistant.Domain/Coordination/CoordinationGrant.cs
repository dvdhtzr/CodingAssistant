using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Coordination;

public enum CoordinationGrantState
{
    Proposed,
    Approved,
    Completed,
    Revoked,
    Expired,
    Interrupted,
}

public enum CoordinationStopReason
{
    Completed,
    OwnerStopped,
    Expired,
    HostRestart,
    ScopeChanged,
    ModelChanged,
    ConflictingOperation,
    FailedPredecessor,
    UncertainOutcome,
    BudgetExhausted,
    NeedsOwnerAuthority,
}

/// <summary>Persisted immutable grant and explicit lifecycle. This is an additional authority
/// check, never a substitute for the target operation's own admission and commit checks.</summary>
public sealed class CoordinationGrant
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private CoordinationGrant()
    {
        Id = BindingJson = BindingSha256 = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public CoordinationPhase Phase { get; private set; }

    public int Revision { get; private set; }

    public int RowVersion { get; private set; }

    public string BindingJson { get; private set; }

    public string BindingSha256 { get; private set; }

    public CoordinationGrantState State { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset ExpiresUtc { get; private set; }

    public DateTimeOffset? ApprovedUtc { get; private set; }

    public DateTimeOffset? FinishedUtc { get; private set; }

    public CoordinationStopReason? StopReason { get; private set; }

    public static CoordinationGrant Propose(CoordinationGrantBinding binding)
    {
        binding.Validate();
        return new CoordinationGrant
        {
            Id = binding.GrantId,
            ProjectId = ProjectId.Parse(binding.ProjectId),
            Phase = binding.Phase,
            Revision = binding.Revision,
            RowVersion = 1,
            BindingJson = Encoding.UTF8.GetString(CanonicalJson.Serialize(binding)),
            BindingSha256 = binding.Digest(),
            CreatedUtc = binding.CreatedUtc,
            ExpiresUtc = binding.ExpiresUtc,
            State = CoordinationGrantState.Proposed,
        };
    }

    public CoordinationGrantBinding Binding()
    {
        CoordinationGrantBinding value;
        try
        {
            value = JsonSerializer.Deserialize<CoordinationGrantBinding>(BindingJson, Json)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        value.Validate();
        if (value.Digest() != BindingSha256 || value.ProjectId != ProjectId.Value ||
            value.GrantId != Id || value.Phase != Phase || value.Revision != Revision ||
            value.CreatedUtc != CreatedUtc || value.ExpiresUtc != ExpiresUtc || RowVersion < 1 ||
            !Enum.IsDefined(State) || (StopReason is { } reason && !Enum.IsDefined(reason)) ||
            (ApprovedUtc is { } approved && (approved < CreatedUtc || approved >= ExpiresUtc)) ||
            (State is CoordinationGrantState.Approved or CoordinationGrantState.Completed && ApprovedUtc is null) ||
            (State == CoordinationGrantState.Proposed && ApprovedUtc is not null) ||
            (State == CoordinationGrantState.Completed && StopReason != CoordinationStopReason.Completed) ||
            (State == CoordinationGrantState.Revoked && StopReason != CoordinationStopReason.OwnerStopped) ||
            (State == CoordinationGrantState.Expired && StopReason != CoordinationStopReason.Expired) ||
            ((State is CoordinationGrantState.Proposed or CoordinationGrantState.Approved) != (FinishedUtc is null)) ||
            ((FinishedUtc is null) != (StopReason is null)) ||
            (FinishedUtc is { } finished && (finished < CreatedUtc || (ApprovedUtc is { } a && finished < a))))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return value;
    }

    public void Approve(int revision, string? hash, string? confirmation, DateTimeOffset now)
    {
        var binding = Binding();
        if (State != CoordinationGrantState.Proposed || revision != Revision || hash != BindingSha256 ||
            confirmation != "APPROVE COORDINATION " + BindingSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        RequireTime(binding, now);
        State = CoordinationGrantState.Approved;
        ApprovedUtc = now;
        RowVersion++;
    }

    public CoordinationGrantBinding RequireApproved(int revision, string? hash, DateTimeOffset now)
    {
        var binding = Binding();
        if (State != CoordinationGrantState.Approved || revision != Revision || hash != BindingSha256 ||
            ApprovedUtc is null || now < ApprovedUtc)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        RequireTime(binding, now);
        return binding;
    }

    public void Revoke(int revision, string? hash, string? confirmation, DateTimeOffset now)
    {
        _ = Binding();
        if (revision != Revision || hash != BindingSha256 ||
            confirmation != "REVOKE COORDINATION " + BindingSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        Finish(CoordinationGrantState.Revoked, CoordinationStopReason.OwnerStopped, now);
    }

    public void Expire(DateTimeOffset now)
    {
        if (now < ExpiresUtc)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        Finish(CoordinationGrantState.Expired, CoordinationStopReason.Expired, now);
    }

    public void Interrupt(CoordinationStopReason reason, DateTimeOffset now)
    {
        if (reason is CoordinationStopReason.Completed or CoordinationStopReason.OwnerStopped or CoordinationStopReason.Expired ||
            !Enum.IsDefined(reason))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        Finish(CoordinationGrantState.Interrupted, reason, now);
    }

    public void Complete(DateTimeOffset now)
    {
        _ = RequireApproved(Revision, BindingSha256, now);
        Finish(CoordinationGrantState.Completed, CoordinationStopReason.Completed, now);
    }

    private void Finish(CoordinationGrantState state, CoordinationStopReason reason, DateTimeOffset now)
    {
        _ = Binding();
        if (State is not (CoordinationGrantState.Proposed or CoordinationGrantState.Approved) ||
            now < CreatedUtc || (ApprovedUtc is { } approved && now < approved))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        State = state;
        StopReason = reason;
        FinishedUtc = now;
        RowVersion++;
    }

    private static void RequireTime(CoordinationGrantBinding binding, DateTimeOffset now)
    {
        if (now < binding.CreatedUtc || now >= binding.ExpiresUtc)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }
}
